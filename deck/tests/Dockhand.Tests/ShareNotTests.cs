using System.Text;
using Dockhand.Actions;
using Dockhand.Actions.Desktop;
using Dockhand.Actions.Popups;
using Dockhand.Actions.ShareNot;
using Dockhand.Core;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Tests;

public sealed class ShareNotTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sharenot").FullName;
    private readonly List<string> _sent = [];
    private readonly List<RunningProgram> _running = [];
    private readonly ShareNotClient _client;

    public ShareNotTests() => _client = Client(installed: true);

    public void Dispose()
    {
        _client.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private string Program => Path.Combine(_dir, "app", "ShareNot.exe");
    private string Personal => Path.Combine(_dir, "docs", "ShareNot");

    private ShareNotClient Client(bool installed)
    {
        if (installed)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Program)!);
            File.WriteAllText(Program, "");
        }
        return new ShareNotClient(new DeckPaths(Path.Combine(_dir, "profile.json"), Path.Combine(_dir, "data")))
        {
            Running = () => [.. _running],
            PathOf = id => id == 1 ? Program : null,
            Launch = (_, arguments) => _sent.Add(string.Join(' ', arguments)),
            Documents = Path.Combine(_dir, "docs"),
            InstallFolders = installed ? [Path.GetDirectoryName(Program)!] : [],
        };
    }

    private string Capture(string name, DateTime? at = null, SKColor? color = null)
    {
        var path = Path.Combine(Personal, "Screenshots", "2026-12", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bitmap = new SKBitmap(8, 4);
        bitmap.Erase(color ?? SKColors.Red);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, png.ToArray());
        if (at is { } time)
            File.SetLastWriteTime(path, time);
        return path;
    }

    [Theory]
    [InlineData("screenshot", "snip", "RectangleRegion")]
    [InlineData("screenshot", "last", "LastRegion")]
    [InlineData("gif", "snip", "ScreenRecorderGIF")]
    [InlineData("gif", "window", "ScreenRecorderGIFActiveWindow")]
    [InlineData("mp4", "snip", "ScreenRecorder")]
    [InlineData("mp4", "last", "StartScreenRecorder")]
    public void A_key_sends_its_capture(string capture, string mode, string command)
    {
        ScreenshotAction.Take(_client, capture, mode, "sharenot");
        Assert.Equal([$"-{command} -silent"], _sent);
    }

    [Fact]
    public void A_recording_is_told_by_its_encoder()
    {
        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        RecordState After(double seconds, params RunningProgram[] programs)
        {
            _running.Clear();
            _running.AddRange(programs);
            _client.CheckRecording(now = now.AddSeconds(seconds));
            return _client.State;
        }
        RunningProgram app = new(1, 0, "ShareNot.exe"), first = new(987_654_321, 1, "ffmpeg.exe"), second = new(987_654_322, 1, "ffmpeg.exe");

        Assert.Equal(RecordState.Idle, After(1, app, new(7, 5, "ffmpeg.exe"))); // another program's
        Assert.Equal(RecordState.Recording, After(1, app, first));
        Assert.Equal(now, _client.StartedAt);
        Assert.Equal(RecordState.Recording, After(1, app, first));
        Assert.Equal(RecordState.Idle, After(1, app));
        Assert.Equal(RecordState.Saving, After(1, app, second)); // the GIF's second run
        Assert.Equal(RecordState.Idle, After(1, app));
        Assert.Equal(RecordState.Recording, After(1, app, first)); // saving is over, so this is a new one
        Assert.Equal(RecordState.Saving, After(1, app, second));   // the switch happened between two looks
        Assert.Equal(RecordState.Recording, After(60, app, first)); // nobody looked for a minute
        Assert.Equal(RecordState.Recording, After(60, app, second));
    }

    [Fact]
    public void Any_recording_key_stops_the_running_one()
    {
        _running.AddRange([new(1, 0, "ShareNot.exe"), new(987_654_321, 1, "ffmpeg.exe")]);
        ScreenshotAction.Take(_client, "gif", "snip", "windows");
        Assert.Equal(["-StopScreenRecording -silent"], _sent);
        Assert.Equal("0:07", RecordingKeyState.Clock(TimeSpan.FromSeconds(7.9)));
        Assert.Equal("1:02:03", RecordingKeyState.Clock(new TimeSpan(1, 2, 3)));
    }

    [Fact]
    public void It_is_found_again_where_it_ran_before()
    {
        using var client = Client(installed: true);
        client.InstallFolders = [];
        Assert.Null(client.FindProgram());
        _running.Add(new(1, 0, "sharenot.exe"));
        Assert.Equal(Program, client.FindProgram());
        _running.Clear();
        Assert.Equal(Program, client.FindProgram());
        File.WriteAllText(Path.Combine(_dir, "data", "sharenot.path"), Path.Combine(_dir, "evil.exe"));
        File.WriteAllText(Path.Combine(_dir, "evil.exe"), "");
        Assert.Null(client.FindProgram());
        Assert.Throws<InvalidOperationException>(() => client.Run("OCR"));
    }

    [Fact]
    public void Its_folders_and_workflows_come_from_its_settings()
    {
        Assert.Equal(Path.Combine(Personal, "Screenshots"), _client.CaptureFolder());
        Assert.Empty(_client.Workflows());
        Directory.CreateDirectory(Personal);
        File.WriteAllText(Path.Combine(Personal, "HotkeysConfig.json"), """
            { "Hotkeys": [ { "TaskSettings": { "Description": "Bug report", "Job": "RectangleRegion" } }, { "TaskSettings": { "Description": "", "Job": "OCR" } }, { "TaskSettings": null } ] }
            """);
        Assert.Equal(["Bug report"], _client.Workflows());

        var shots = Path.Combine(_dir, "shots");
        File.WriteAllText(Path.Combine(Personal, "ApplicationConfig.json"),
            System.Text.Json.JsonSerializer.Serialize(new { UseCustomScreenshotsPath = true, CustomScreenshotsPath = shots }));
        Assert.Equal(shots, _client.CaptureFolder());
        File.WriteAllText(Path.Combine(Personal, "ApplicationConfig.json"), "{ half");
        Assert.Equal(Path.Combine(Personal, "Screenshots"), _client.CaptureFolder());

        File.WriteAllText(Path.Combine(_dir, "app", "PersonalPath.cfg"), Path.Combine(_dir, "mine"));
        Assert.Equal(Path.Combine(_dir, "mine"), _client.PersonalFolder());
        File.WriteAllText(Path.Combine(_dir, "app", "Portable"), "");
        Assert.Equal(Path.Combine(_dir, "app", "ShareNot"), _client.PersonalFolder());
    }

    [Fact]
    public async Task The_newest_capture_is_followed()
    {
        Capture("old.png", DateTime.Now.AddHours(-2));
        var before = Capture("before.png", DateTime.Now.AddHours(-1));
        Assert.Equal(before, _client.LatestPath());
        using (_client.Watch())
        {
            await Wait.Until(() => _client.Latest?.Path == before);
            var next = Capture("next.png");
            await Wait.Until(() => _client.Latest?.Path == next);
            Assert.NotNull(_client.Latest!.Picture);
            var video = Path.Combine(Path.GetDirectoryName(next)!, "clip.mp4");
            File.WriteAllText(Path.ChangeExtension(video, null) + "-temp.mp4", "x");
            File.WriteAllText(video, "x");
            File.SetLastWriteTime(video, DateTime.Now.AddMinutes(1));
            await Wait.Until(() => _client.Latest?.Path == video);
            Assert.Null(_client.Latest!.Picture);
        }
    }

    [Fact]
    public void The_capture_menu_offers_what_is_there()
    {
        Directory.CreateDirectory(Personal);
        File.WriteAllText(Path.Combine(Personal, "HotkeysConfig.json"), """{ "Hotkeys": [ { "TaskSettings": { "Description": "Bug report" } } ] }""");
        Assert.Equal(["Screenshot", "GIF", "MP4", "Window", "Whole screen", "Same area again", "Read text", "Bug report"], Names(new CaptureMenu(_client)));

        _running.AddRange([new(1, 0, "ShareNot.exe"), new(987_654_321, 1, "ffmpeg.exe")]);
        Assert.Equal(["Stop recording", "Screenshot", "Window"], Names(new CaptureMenu(_client)).Take(3));

        _running.Clear();
        File.Delete(Program); // uninstalled
        using var none = Client(installed: false);
        Assert.Equal(["Screenshot", "Window", "Whole screen"], Names(new CaptureMenu(none)));
        Assert.Empty(Names(new LatestCaptureMenu(none)));

        File.WriteAllText(Program, "");
        Capture("a.png");
        Assert.Equal(["Edit", "Copy", "Pin on top", "Read its text", "Show in folder"], Names(new LatestCaptureMenu(_client)));
    }

    [Fact]
    public void Entries_can_be_sorted_renamed_and_hidden()
    {
        Directory.CreateDirectory(Personal);
        File.WriteAllText(Path.Combine(Personal, "HotkeysConfig.json"), """{ "Hotkeys": [ { "TaskSettings": { "Description": "Bug report" } } ] }""");
        CaptureMenu Menu()
        {
            var menu = new CaptureMenu(_client);
            menu.Bind("Capture", new DeckMenu
            {
                Items = [new("workflow:Bug report", "Bug report") { Label = "Bug" }, new("workflow:Gone", "Gone"), new("gif", "GIF"), new("screenshot", "Screenshot") { Hidden = true }, new("last", "x") { Hidden = true }],
            });
            return menu;
        }
        Assert.Equal(["Bug", "GIF", "MP4", "Window", "Whole screen", "Read text"], Names(Menu())); // what isn't listed follows
        _running.AddRange([new(1, 0, "ShareNot.exe"), new(987_654_321, 1, "ffmpeg.exe")]);
        Assert.Equal(["Stop recording", "Bug", "Window"], Names(Menu()).Take(3));

        Capture("a.png");
        var latest = new LatestCaptureMenu(_client);
        latest.Bind("Latest capture", new DeckMenu { Items = [new("pin", "Pin on top") { Label = "Stick" }, new("edit", "Edit") { Hidden = true }] });
        Assert.Equal(["Stick", "Copy", "Read its text", "Show in folder"], Names(latest));
        var none = new LatestCaptureMenu(_client);
        none.Bind("Latest capture", new DeckMenu { Items = [.. CaptureTools.All.Select(t => new MenuPick(t.Id, t.Name) { Hidden = true })] });
        Assert.Empty(Names(none));
    }

    [Fact]
    public async Task Choosing_sends_after_the_menu_is_gone()
    {
        var menu = new CaptureMenu(_client);
        Names(menu);
        menu.Turn(1);
        var work = menu.Choose(pressed: true)!;
        var task = work();
        Assert.Empty(_sent);
        await task;
        Assert.Equal(["-ScreenRecorderGIF -silent"], _sent);

        var path = Capture("a.png");
        var latest = new LatestCaptureMenu(_client);
        await latest.Choose(pressed: true)!();
        Assert.Equal($"-ImageEditor {path} -silent", _sent[^1]);
    }

    private static List<string> Names(ChoiceMenu menu)
    {
        var names = new List<string>();
        while (menu.Selected is { } name && !names.Contains(name))
        {
            names.Add(name);
            menu.Turn(1);
        }
        return names;
    }

    private sealed class FakeDisplay : IPopupDisplay
    {
        public volatile PopupPicture? Picture;
        public bool IsAvailable => true;
        public void Show(PopupPicture picture) => Picture = picture;
        public void Hide() => Picture = null;
    }

    [Fact]
    public async Task A_key_can_bring_its_menu_along()
    {
        var path = Path.Combine(_dir, "deck.json");
        File.WriteAllText(path, """{ "pages": { "main": { "keys": [ { "action": "sharenot.latest" } ], "knobs": [ { "action": "sharenot.latest" } ] } } }""");
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_dir, "data")), new FakeDeviceSource(DeviceModels.Find(0x0300, 0x3002)!));
        builder.Services.AddBuiltInActions();
        builder.Services.AddSingleton(_client);
        var display = new FakeDisplay();
        builder.Services.AddSingleton<IPopupDisplay>(display);
        using var host = builder.Build();
        await host.StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        var popups = host.Services.GetRequiredService<PopupMenus>();
        await Wait.Until(() => runtime.Model is not null);
        Capture("a.png");
        runtime.Simulate(new(Control.Key(0), InputKind.Down));
        runtime.Simulate(new(Control.Key(0), InputKind.Up));
        Assert.True(popups.IsOpen);
        await Wait.Until(() => display.Picture is not null);
        runtime.Simulate(new(Control.Knob(1), InputKind.Down)); // the menu's own knob, not the key's number
        await Wait.Until(() => _sent.Count == 1);
        Assert.StartsWith("-ImageEditor", _sent[0]);
        await host.StopAsync();
    }

    [Fact]
    public async Task A_key_that_opens_the_capture_menu_shows_the_recording()
    {
        var path = Path.Combine(_dir, "deck.json");
        File.WriteAllText(path, """{ "pages": { "main": { "keys": [ { "menu": "Capture" }, { "menu": "Latest capture" } ] } } }""");
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_dir, "data")), new FakeDeviceSource(DeviceModels.Find(0x0300, 0x3002)!));
        builder.Services.AddBuiltInActions();
        builder.Services.AddSingleton(_client);
        var recording = false;
        _client.Running = () => recording ? [new(1, 0, "ShareNot.exe"), new(987_654_321, 1, "ffmpeg.exe")] : [];
        using var host = builder.Build();
        await host.StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        bool Red(int key)
        {
            if (runtime.Snapshot().Frames?.GetValueOrDefault(key) is not { } png)
                return false;
            using var bitmap = SKBitmap.Decode(png);
            return bitmap.GetPixel(72, 14) is { Red: > 150, Green: < 60 };
        }
        await Wait.Until(() => runtime.Snapshot().Frames?.GetValueOrDefault(0) is not null);
        Assert.False(Red(0));
        recording = true;
        await Wait.Until(() => Red(0));
        Assert.False(Red(1), "only the capture menu's key");
        recording = false;
        await Wait.Until(() => !Red(0));
        await host.StopAsync();
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData(""", "double": { "action": "sharenot.text" }""", 0)]
    [InlineData(""", "long": { "action": "sharenot.text" }""", 0)]
    [InlineData(""", "double": { "action": "sharenot.text" }, "pressAtOnce": true""", 0)]
    [InlineData("double", 1)]
    [InlineData("long", 2)]
    public async Task A_recording_key_starts_and_stops_with_any_press(string more, int how)
    {
        const string gif = """ "action": "system.screenshot", "settings": { "capture": "gif", "tool": "sharenot" } """;
        var key = how == 0 ? $$"""{ {{gif}} {{more}} }""" : $$"""{ "action": "sharenot.workflow", "{{more}}": { {{gif}} } }""";
        var path = Path.Combine(_dir, "deck.json");
        File.WriteAllText(path, $$"""{ "pages": { "main": { "keys": [ {{key}} ] } } }""");
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_dir, "data")), new FakeDeviceSource(DeviceModels.Find(0x0300, 0x3002)!));
        builder.Services.AddBuiltInActions();
        builder.Services.AddSingleton(_client);
        using var host = builder.Build();
        await host.StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        await Wait.Until(() => runtime.Model is not null);
        _running.Add(new(1, 0, "ShareNot.exe"));
        async Task Do()
        {
            for (var n = 0; n < (how == 1 ? 2 : 1); n++)
            {
                runtime.Simulate(new(Control.Key(0), InputKind.Down));
                if (how == 2) await Task.Delay(700);
                runtime.Simulate(new(Control.Key(0), InputKind.Up));
            }
        }
        await Do();
        await Wait.Until(() => _sent.Count == 1);
        await Task.Delay(500);
        Assert.Equal(["-ScreenRecorderGIF -silent"], _sent);
        _running.Add(new(987_654_321, 1, "ffmpeg.exe"));
        await Do();
        await Wait.Until(() => _sent.Count == 2);
        await Task.Delay(500);
        Assert.Equal(["-ScreenRecorderGIF -silent", "-StopScreenRecording -silent"], _sent);
        await host.StopAsync();
    }

    [Theory]
    [InlineData("double")]
    [InlineData("long")]
    public async Task A_double_or_long_press_opens_the_menu_an_action_brings_along(string which)
    {
        var path = Path.Combine(_dir, "deck.json");
        File.WriteAllText(path, $$"""{ "pages": { "main": { "keys": [ { "action": "sharenot.text", "{{which}}": { "action": "sharenot.latest" } } ] } } }""");
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_dir, "data")), new FakeDeviceSource(DeviceModels.Find(0x0300, 0x3002)!));
        builder.Services.AddBuiltInActions();
        builder.Services.AddSingleton(_client);
        builder.Services.AddSingleton<IPopupDisplay>(new FakeDisplay());
        using var host = builder.Build();
        await host.StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        var popups = host.Services.GetRequiredService<PopupMenus>();
        await Wait.Until(() => runtime.Model is not null);
        Capture("a.png");
        for (var n = 0; n < (which == "double" ? 2 : 1); n++)
        {
            runtime.Simulate(new(Control.Key(0), InputKind.Down));
            if (which == "long")
                await Task.Delay(700);
            runtime.Simulate(new(Control.Key(0), InputKind.Up));
        }
        await Wait.Until(() => popups.IsOpen);
        Assert.Empty(_sent);
        await host.StopAsync();
    }

    [Fact]
    public void The_editor_can_create_every_action()
    {
        using var catalog = new Dockhand.Editor.ActionCatalogView();
        // A picture that can't be drawn becomes the same "ERROR" key for each action that lacks something.
        var pictures = catalog.Registry.All.GroupBy(r => Convert.ToHexString(catalog.Preview(new Slot { Action = r.Id })));
        Assert.All(pictures, same => Assert.Single(same));
        Assert.Empty(catalog.ShareNotWorkflows);
    }

    [Fact]
    public void The_clipboard_gets_a_file_and_a_picture()
    {
        var drop = FileClipboard.ToFileDrop(@"C:\a b.png");
        Assert.Equal((20, 1), (BitConverter.ToInt32(drop, 0), BitConverter.ToInt32(drop, 16)));
        Assert.Equal("C:\\a b.png\0\0", Encoding.Unicode.GetString(drop, 20, drop.Length - 20));
        var dib = FileClipboard.ToDib(Capture("a.png"))!;
        Assert.Equal((40, 8, 4), (BitConverter.ToInt32(dib, 0), BitConverter.ToInt32(dib, 4), BitConverter.ToInt32(dib, 8)));
        Assert.Equal(40 + 8 * 4 * 4, dib.Length);
        Assert.Equal([0, 0, 255], dib[40..43]);
    }

    /// <summary>Pictures for the pull request, only with DOCKHAND_SCREENSHOTS set.</summary>
    [Fact]
    public async Task Recording_and_latest_capture_look_right()
    {
        if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is not { Length: > 0 } output)
            return;
        _running.AddRange([new(1, 0, "ShareNot.exe"), new(987_654_321, 1, "ffmpeg.exe")]);
        _client.CheckRecording(DateTime.UtcNow.AddSeconds(-42));
        var record = new ScreenshotAction(_client);
        record.BindSettings(System.Text.Json.JsonSerializer.SerializeToElement(new { capture = "mp4" }));
        var latest = new LatestCaptureAction(_client);
        latest.BindSettings(null);
        await _client.LoadAsync(Capture("a.png", color: SKColors.SteelBlue));
        foreach (var (name, draw) in new (string, Action<KeyCanvas>)[] { ("recording", record.Render), ("latest", latest.Render) })
        {
            using var surface = SKSurface.Create(new SKImageInfo(144, 144));
            draw(new KeyCanvas(surface.Canvas));
            using var png = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(output, $"sharenot-{name}.png"), png.ToArray());
        }
        foreach (var look in new[] { ChoiceMenu.List, ChoiceMenu.Dial })
        {
            var menu = new CaptureMenu(_client) { Look = look, Title = "Capture" };
            menu.Turn(1);
            var picture = new PopupPicture(menu.Size, menu.Round, 1, 1, false, menu.Draw, null, CaptureTools.Green);
            using var surface = SKSurface.Create(new SKImageInfo((int)picture.Size.Width * 2, (int)picture.Size.Height * 2));
            picture.Paint(surface.Canvas, 2);
            using var png = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(output, $"sharenot-menu-{look}.png"), png.ToArray());
        }
    }
}
