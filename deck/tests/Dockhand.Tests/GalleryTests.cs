using System.Text.Json;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Editor;
using SkiaSharp;

namespace Dockhand.Tests;

/// <summary>Renders the built-in keys' default looks into one image (only with DOCKHAND_SCREENSHOTS set).</summary>
public sealed class GalleryTests
{
    [Fact]
    public void Key_gallery()
    {
        var output = Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS");
        if (string.IsNullOrEmpty(output))
            return;
        Slot S(string action, object? settings = null, string? title = null) =>
            new() { Action = action, Title = title, Settings = settings is null ? null : JsonSerializer.SerializeToElement(settings) };
        var slots = new[]
        {
            S("system.hotkey", new { keys = new[] { "Ctrl+Shift+M" } }, "Mute Teams"),
            S("media.key", new { key = "playPause" }),
            S("media.key", new { key = "next" }),
            S("media.key", new { key = "mute" }),
            S("deck.page", new { page = "apps" }),
            S("deck.page", new { page = "back" }),
            S("system.launch", new { path = @"C:\Program Files\Code\Code.exe", label = "VS Code" }),
            S("system.url", new { path = "https://github.com", label = "GitHub" }),
            S("system.text", new { text = "Kind regards", label = "Sign-off" }),
            S("deck.multi", new { label = "Stream setup" }),
            S("deck.toggle", new { label = "Focus" }),
            S("info.clock", new { dateFormat = "ddd d MMM" }),
            S("system.hotkey", new { keys = new[] { "Ctrl+Shift+M" }, icon = "mic-off" }, "Mic"),
            S("system.launch", new { path = "spotify:", icon = "brand:spotify", label = "Spotify" }),
            S("system.url", new { path = "https://github.com", icon = "brand:github", label = "GitHub" }),
            S("system.launch", new { path = "discord:", icon = "brand:discord", label = "Discord" }),
            S("system.launch", new { path = "obs64.exe", icon = "brand:obsstudio", label = "OBS" }),
            S("audio.mute", new { device = "microphone" }),
            S("audio.mute", new { device = "speakers" }),
            S("info.timer", new { mode = "countdown", minutes = 25, label = "Focus" }),
            S("info.timer", new { mode = "stopwatch" }),
            S("system.screenshot", new { mode = "snip" }),
            S("system.close", new { process = "spotify" }),
            S("mouse.event", new { action = "scrollDown" }),
            S("system.password", new { secret = "Mail" }),
            S("system.script", new { file = @"C:\Scripts\backup.ps1" }),
            S("info.stats", new { metric = "ram" }),
            S("info.stats", new { metric = "disk", drive = "/" }),
            S("info.stats", new { metric = "ram", display = "graph" }),
            S("info.stats", new { metric = "temperature" }),
        };
        using var catalog = new ActionCatalogView();
        foreach (var preset in new[] { KeyStyle.Modern, KeyStyle.Glass, KeyStyle.Cartoon })
        {
            const int cell = 144, gap = 16, cols = 6;
            var rows = (slots.Length + cols - 1) / cols;
            using var surface = SKSurface.Create(new SKImageInfo(cols * (cell + gap) + gap, rows * (cell + gap) + gap));
            surface.Canvas.Clear(new SKColor(0x0A, 0x0D, 0x14));
            var style = new KeyStyle { Preset = preset };
            for (var i = 0; i < slots.Length; i++)
            {
                using var key = SKImage.FromEncodedData(catalog.Preview(slots[i], style));
                var x = gap + i % cols * (cell + gap);
                var y = gap + i / cols * (cell + gap);
                surface.Canvas.Save();
                surface.Canvas.ClipRoundRect(new SKRoundRect(new SKRect(x, y, x + cell, y + cell), 14), antialias: true);
                surface.Canvas.DrawImage(key, x, y);
                surface.Canvas.Restore();
            }
            using var png = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(output, $"keys-{preset}.png"), png.ToArray());
        }
    
        // The screensaver across a 2×3 deck, with an animated picture if one is given.
        var picture = Environment.GetEnvironmentVariable("DOCKHAND_SCREENSAVER_IMAGE");
        var frame = AnimatedImage.Load(picture)?.FrameAt(TimeSpan.FromMilliseconds(400));
        var screen = new Dockhand.Core.Configuration.ScreenSettings { ScreensaverImage = picture };
        {
            const int cell = 144, gap = 16;
            using var surface = SKSurface.Create(new SKImageInfo(3 * (cell + gap) + gap, 2 * (cell + gap) + gap));
            surface.Canvas.Clear(new SKColor(0x0A, 0x0D, 0x14));
            var now = new DateTime(2026, 12, 22, 9, 41, 0);
            for (var i = 0; i < 6; i++)
            {
                var (col, row) = (i % 3, i / 3);
                using var key = SKImage.FromEncodedData(KeyRenderer.RenderPreviewPng(c =>
                    Dockhand.Core.Runtime.DeckRuntime.DrawScreensaver(c, screen, frame, null, col, row, 3, 2, now)));
                var x = gap + col * (cell + gap);
                var y = gap + row * (cell + gap);
                surface.Canvas.Save();
                surface.Canvas.ClipRoundRect(new SKRoundRect(new SKRect(x, y, x + cell, y + cell), 14), antialias: true);
                surface.Canvas.DrawImage(key, x, y);
                surface.Canvas.Restore();
            }
            using var png = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(output, "screensaver.png"), png.ToArray());
        }
    }
}
