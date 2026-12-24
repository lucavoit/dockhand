using Avalonia.Controls;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Editor;
using SkiaSharp;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>The visuals in the editor: under Deck for all keys, and the states of a single key.</summary>
public sealed class VisualsEditorTests : EditorWindowTests
{
    private const string Profile = """{ "pages": { "main": { "keys": [ { "action": "audio.mute", "settings": { "device": "microphone" } }, { "action": "info.clock" }, { "action": "info.timer" } ] } } }""";

    [Fact]
    public Task Visuals_are_set_under_deck_and_only_what_differs_is_saved()
    {
        var session = Session(Profile);
        return WithWindow(session, async d =>
        {
            await d.Click("DeckButton");
            Assert.Null(session.Document.Profile.Visuals);
            await d.Click("OpenDayNight");
            Assert.Null(d.Try<TextBox>("Field_dayFrom"));
            await d.Click("Switch_time");
            d.Find<TextBox>("Field_dayFrom").Text = "06:30";
            await d.Settle();
            Assert.Equal("06:30", session.Visuals.Theme!.DayFrom);
            d.Find<Slider>("NightBrightness").Value = 40;
            await d.Settle();
            Assert.Equal((100, 40), (session.Visuals.Theme.DayBrightness, session.Visuals.Theme.NightBrightness));
            d.Shot("themes-6-day-night.png");

            await d.Click("DeckBack");
            await d.Click("OpenLive");
            Assert.Null(d.Try<ComboBox>("Field_strength"));
            d.Find<ComboBox>("Field_keys").SelectedItem = AlbumSettings.Music;
            await d.Settle();
            Assert.NotNull(d.Try<ComboBox>("Field_strength"));
            await d.Click("DeckBack");
            await d.Click("OpenMotion");
            d.Find<ComboBox>("Field_page").SelectedItem = MotionSettings.Slide;
            await d.Settle();
            Assert.Equal(MotionSettings.Slide, session.Visuals.Motion!.Page);
            Assert.Equal(AlbumSettings.Music, session.Visuals.Album!.Keys);
            Assert.Equal("06:30", session.Visuals.Theme!.DayFrom);
            Assert.False(d.Find<Button>("CheckSpeed").IsEnabled); // no deck runs here

            d.Find<ComboBox>("Field_page").SelectedItem = MotionSettings.Flap;
            await d.Click("DeckBack");
            await d.Click("OpenLive");
            d.Find<ComboBox>("Field_keys").SelectedItem = AlbumSettings.None;
            await d.Settle();
            Assert.Null(session.Visuals.Motion);
            Assert.Null(session.Visuals.Album);
        });
    }

    [Fact]
    public Task A_key_has_its_own_look_for_each_state()
    {
        var session = Session(Profile);
        return WithWindow(session, async d =>
        {
            session.Select(Control.Key(1));
            await d.Settle();
            Assert.Null(d.Try<Button>("Fold_live")); // a clock has no states
            session.Select(Control.Key(0));
            await d.Settle();
            await d.Click("Row_Picture"); // states are part of how the key looks
            await d.Click("Fold_live");
            var fold = d.Find<Button>("Fold_live");
            var scroll = Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<ScrollViewer>(fold)!;
            scroll.Offset = new Avalonia.Vector(0, scroll.Offset.Y + Avalonia.VisualExtensions.TranslatePoint(fold, default, scroll)!.Value.Y - 20);
            await d.Settle();
            d.Shot("visuals-live.png");

            session.SetLive(Control.Key(0), "muted", System.Text.Json.JsonSerializer.SerializeToElement(new { look = LiveLook.Fill, pulse = true }));
            Assert.Equal(LiveLook.Fill, session.SlotOf(Control.Key(0))!.Live!["muted"].Look);
            session.SetLive(Control.Key(0), "muted", null);
            Assert.Null(session.SlotOf(Control.Key(0))!.Live);
        });
    }

    /// <summary>All looks in one picture, to judge them by eye (only with DOCKHAND_SCREENSHOTS set).</summary>
    [Fact]
    public void Visuals_gallery()
    {
        if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is not { Length: > 0 } output)
            return;
        using var catalog = new ActionCatalogView();
        using var cover = Cover();
        var colors = AlbumColors.From(cover);
        (string Action, string State, float? Progress, Action<KeyCanvas> Face)[] keys =
        [
            ("audio.mute", "muted", null, c => c.IconAndLabel((x, y, s) => c.Icon("mic-off", x, y, s, Core.Actions.Theme.Error), "Muted", Core.Actions.Theme.Text)),
            ("audio.mute", "on", null, c => c.IconAndLabel((x, y, s) => c.Icon("mic", x, y, s, Core.Actions.Theme.Ok), "Mic on", Core.Actions.Theme.Text)),
            ("info.timer", "running", 0.4f, Time("03:00", "Running")), ("info.timer", "ending", 0.9f, Time("00:18", "Running")), ("info.timer", "done", 1, Time("00:00", "Done")),
            ("info.stats", "normal", 0.34f, Load("34%")), ("info.stats", "high", 0.78f, Load("78%")), ("info.stats", "max", 0.95f, Load("95%")),
            ("toggl.timer", "idle", null, c => c.Text("No timer", 72, 80, 20, Core.Actions.Theme.Text, FontWeight.Bold)),
        ];
        KeyStyle?[] rows =
        [
            null, new() { Preset = "glass" }, new() { Preset = "cartoon" },
            .. Themes.BuiltIn.SelectMany(t => new[] { t.Theme.StyleAt(false), t.Theme.StyleAt(true) }),
            new() { Album = Album("icons") }, new() { Album = Album("key") }, new() { Album = Album("key"), Preset = "glass" }, new() { Album = Album("key"), Preset = "cartoon" }, new() { Album = Album("cover") },
        ];
        AlbumKey Album(string strength) => new(colors, cover, strength, 0, 0, 3, 2);
        Slot[] plain = [new() { Action = "media.key" }, new() { Action = "info.clock" }, new() { Action = "system.url", Settings = System.Text.Json.JsonSerializer.SerializeToElement(new { path = "https://github.com", icon = "brand:github", label = "GitHub" }) }];
        const int cell = 160;
        using var surface = SKSurface.Create(new SKImageInfo((keys.Length + plain.Length) * cell + 16, rows.Length * cell + 16));
        surface.Canvas.Clear(new SKColor(0x0A, 0x0D, 0x14));
        for (var r = 0; r < rows.Length; r++)
        {
            for (var k = 0; k < keys.Length + plain.Length; k++)
            {
                var row = rows[r]?.Album is { } a ? KeyStyle.Merge(rows[r], new KeyStyle { Album = a with { Column = k % 3, Row = k / 3 % 2 } }) : rows[r];
                byte[] png;
                if (k < keys.Length)
                {
                    var key = keys[k];
                    var style = KeyStyle.Merge(row, new KeyStyle { Live = new LiveKey(LiveStateAttribute.Of(catalog.Registry.Find(key.Action)), null) });
                    png = KeyRenderer.RenderPreviewPng(c => { c.Live(key.State, out _, progress: key.Progress); key.Face(c); }, style: style);
                }
                else
                    png = catalog.Preview(plain[k - keys.Length], row);
                using var image = SKImage.FromEncodedData(png);
                surface.Canvas.DrawImage(image, 16 + k * cell, 16 + r * cell);
            }
        }
        using var data = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(output, "visuals.png"), data.ToArray());

        // One page change, picture by picture, on six keys.
        var kinds = new[] { MotionSettings.Flap, MotionSettings.Slide, MotionSettings.Deal, MotionSettings.Fade };
        using var film = SKSurface.Create(new SKImageInfo(7 * 260, kinds.Length * 190));
        film.Canvas.Clear(new SKColor(0x0A, 0x0D, 0x14));
        SKPicture Of(Slot slot, string background) => KeyRenderer.Record(c => { using var i = SKImage.FromEncodedData(catalog.Preview(slot, new KeyStyle { Background = background })); c.Canvas.DrawImage(i, 0, 0); }, null, out _);
        var (from, to) = (Enumerable.Range(0, 6).Select(i => Of(plain[i % 3], "#1a1b20")).ToArray(), Enumerable.Range(0, 6).Select(i => Of(plain[(i + 1) % 3], "#0c4a35")).ToArray());
        for (var f = 0; f < 7; f++)
            for (var n = 0; n < kinds.Length; n++)
                for (var key = 0; key < 6; key++)
                {
                    var (k, kind, p) = (key, kinds[n], (f + 1) / 8f);
                    using var image = SKImage.FromEncodedData(KeyRenderer.RenderPreviewPng(c => KeyMotion.Change(c.Canvas, kind, i => from[i], i => to[i], p, k, 3, 6, 1)));
                    film.Canvas.DrawImage(image, SKRect.Create(f * 260 + key % 3 * 82, n * 190 + key / 3 * 82, 72, 72), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                }
        using var strip = film.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(output, "visuals-pages.png"), strip.ToArray());
    }

    private static Action<KeyCanvas> Time(string time, string status) => c =>
    {
        c.Text("Tea", 72, 44, 18, Core.Actions.Theme.Dim, FontWeight.SemiBold);
        c.Text(time, 72, 88, status == "Done" ? 42 : 35, Core.Actions.Theme.Text, FontWeight.Bold);
        c.Text(status, 72, 118, 15, Core.Actions.Theme.Dim, FontWeight.SemiBold);
    };

    private static Action<KeyCanvas> Load(string value) => c =>
    {
        c.Text(value, 72, 82, 40, Core.Actions.Theme.Text, FontWeight.Bold);
        c.Text("CPU", 72, 106, 17, Core.Actions.Theme.Text, FontWeight.SemiBold);
    };

    private static SKImage Cover()
    {
        using var surface = SKSurface.Create(new SKImageInfo(300, 300));
        surface.Canvas.Clear(new SKColor(0xC4, 0x3A, 0x87));
        using var paint = new SKPaint { Color = new SKColor(0x1B, 0x1C, 0x6B), IsAntialias = true };
        surface.Canvas.DrawRect(0, 190, 300, 110, paint);
        paint.Color = new SKColor(0xFF, 0xDF, 0x57);
        surface.Canvas.DrawCircle(190, 110, 60, paint);
        return surface.Snapshot();
    }
}
