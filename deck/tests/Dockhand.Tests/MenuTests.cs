#pragma warning disable CS0618 // Bitmap.Save(string): the simple overload is enough for test screenshots
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Dockhand.Actions;
using Dockhand.Actions.Media;
using Dockhand.Actions.Popups;
using Dockhand.Actions.Toggl;
using Dockhand.Core;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using Dockhand.Core.Security;
using Dockhand.Device;
using Dockhand.Editor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>Any control opens a menu; its knob turns and chooses.</summary>
public sealed class MenuTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dockhand-knob-").FullName;

    // ---- opening, turning, choosing ----

    private sealed class FakeDisplay : IPopupDisplay
    {
        public bool IsAvailable { get; set; } = true;
        public volatile PopupPicture? Picture;
        public void Show(PopupPicture picture) => Picture = picture;
        public void Hide() => Picture = null;
    }

    public sealed class Log
    {
        public List<string> Lines { get; } = [];
        public void Add(string line) { lock (Lines) Lines.Add(line); }
        public string[] Take() { lock (Lines) { var all = Lines.ToArray(); Lines.Clear(); return all; } }
    }

    public sealed class TestKnob(Log log) : DeckAction
    {
        public override Task OnKeyDownAsync() { log.Add("press"); return Task.CompletedTask; }
        public override Task OnTurnAsync(int delta) { log.Add("turn " + delta); return Task.CompletedTask; }
    }

    /// <summary>Like a script that ends with an error: the key would flash red.</summary>
    public sealed class FailingAction : DeckAction
    {
        public override Task OnKeyDownAsync() { ShowAlert(); return Task.CompletedTask; }
    }

    public sealed class TestMenu(Log log) : PopupMenu
    {
        private int _at;
        public override SKSize Size => new(200, 100);
        public override void Turn(int delta) => _at += delta;
        public override Func<Task>? Choose(bool pressed)
        {
            log.Add($"{(pressed ? "pressed" : "waited")} {_at}");
            return _at switch { 0 => null, 9 => () => throw new InvalidOperationException("No connection"), _ => () => { log.Add("done " + _at); return Task.CompletedTask; } };
        }
        public override void Draw(KeyCanvas canvas) => canvas.Text(_at.ToString(), 100, 50, 20, SKColors.White);
    }

    private async Task WithDeck(Func<DeckRuntime, PopupMenus, FakeDisplay, Log, Task> test)
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, """
            { "startPage": "main", "style": { "preset": "cartoon", "background": "#ff0000" },
              "menus": { "Work": { "show": "test", "knob": 0, "seconds": 1 }, "Slow": { "show": "test", "knob": 1, "seconds": 0, "style": { "preset": "modern", "background": "#00ff00" } },
                         "Mine": { "knob": 0, "entries": [ { "action": "test.fail", "title": "Server" }, { "action": "test.knob", "settings": { "label": "Go" } } ] } },
              "pages": {
              "main": { "keys": [ { "action": "test.knob" }, { "menu": "work", "style": { "preset": "glass", "textSize": 150 } }, { "action": "test.knob", "menu": "Slow" }, { "menu": "Mine" }, { "menu": "Gone" } ],
                        "buttons": [ { "menu": "Work" } ],
                        "knobs": [ { "action": "test.knob", "menu": "Work" }, { "action": "test.knob" }, { "menu": "Work" } ] },
              "other": {} } }
            """);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var display = new FakeDisplay();
        builder.Services.AddSingleton<IPopupDisplay>(display);
        builder.Services.AddSingleton<Log>();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_dir, "data")), new FakeDeviceSource(DeviceModels.Find(0x0300, 0x3002)!));
        builder.Services.AddDeckAction<TestKnob>("test.knob");
        builder.Services.AddDeckAction<FailingAction>("test.fail");
        builder.Services.AddPopupMenu<TestMenu>("test", "Test", "");
        builder.Services.AddPopupMenu<OwnMenu>(DeckMenu.Own, "Own", "");
        using var host = builder.Build();
        await host.StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        await Wait.Until(() => runtime.Model is not null);
        await test(runtime, host.Services.GetRequiredService<PopupMenus>(), display, host.Services.GetRequiredService<Log>());
        await host.StopAsync();
    }

    private static void Press(DeckRuntime runtime, Control control)
    {
        runtime.Simulate(new InputEvent(control, InputKind.Down));
        runtime.Simulate(new InputEvent(control, InputKind.Up));
    }

    private static void Turn(DeckRuntime runtime, Control control, int delta) => runtime.Simulate(new InputEvent(control, InputKind.Turn, delta));

    [Fact]
    public Task A_key_opens_its_menu_and_the_set_knob_chooses() => WithDeck(async (runtime, popups, display, log) =>
    {
        var knob = Control.Knob(0);
        Turn(runtime, knob, 1);
        await Wait.Until(() => log.Take() is ["turn 1"], because: "the knob does its normal job while no menu is open");

        foreach (var opener in new[] { Control.Key(1), Control.Button(0), Control.Knob(2), knob })
        {
            Press(runtime, opener);
            Assert.True(popups.IsOpen, opener.ToString());
            await Wait.Until(() => display.Picture is not null);
            Turn(runtime, knob, 1);
            Turn(runtime, knob, 1);
            Press(runtime, knob);
            Assert.False(popups.IsOpen);
            var lines = new List<string>();
            await Wait.Until(() => { lines.AddRange(log.Take()); return lines.Count >= 2; });
            Assert.Equal(["pressed 2", "done 2"], lines); // the knob's own turn and press stay out of it
            Turn(runtime, knob, 1);
            await Wait.Until(() => display.Picture is null, because: "closed after the frame lit up");
            Assert.Empty(log.Take()); // still turning for the choice
        }
        Turn(runtime, knob, 1);
        await Wait.Until(() => log.Take() is ["turn 1"], because: "it has its normal job back");
        Press(runtime, Control.Knob(1));
        await Wait.Until(() => log.Take() is ["press"], because: "a knob without a menu is unchanged");
    });

    [Theory]
    [InlineData("{}", "toggl.knob")]
    [InlineData("""{ "Mine": { "show": "toggl", "knob": 1, "look": "dial" } }""", "Mine")]
    public async Task A_knob_with_the_project_picker_opens_the_popup(string menus, string name)
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, $$"""{ "menus": {{menus}}, "pages": { "main": { "knobs": [ { "action": "toggl.knob" }, { "action": "test.knob" }, { "action": "toggl.knob" } ] } } }""");
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var display = new FakeDisplay();
        builder.Services.AddSingleton<IPopupDisplay>(display);
        builder.Services.AddSingleton<Log>();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_dir, "data")), new FakeDeviceSource(DeviceModels.Find(0x0300, 0x3002)!));
        builder.Services.AddDeckAction<TestKnob>("test.knob");
        builder.Services.AddDeckAction<TestKnob>("toggl.knob", placement: ActionPlacement.Knob, menu: "toggl");
        builder.Services.AddPopupMenu<TestMenu>("toggl", "Toggl", "");
        using var host = builder.Build();
        await host.StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        var popups = host.Services.GetRequiredService<PopupMenus>();
        var log = host.Services.GetRequiredService<Log>();
        await Wait.Until(() => runtime.Model is not null);

        // A press opens it, the same small knob turns and chooses, whatever knob the menu names.
        Press(runtime, Control.Knob(2));
        Assert.True(popups.IsOpen, name);
        runtime.Simulate(new(Control.Knob(2), InputKind.Turn, 2));
        await Wait.Until(() => display.Picture is not null); // or its end below can't be told from its start
        Press(runtime, Control.Knob(2));
        await Wait.Until(() => log.Take().Contains("done 2"));
        await Wait.Until(() => display.Picture is null);

        // A turn opens it too and already counts; another picker's turn leaves the open one alone.
        runtime.Simulate(new(Control.Knob(0), InputKind.Turn, 1));
        Assert.True(popups.IsOpen);
        runtime.Simulate(new(Control.Knob(2), InputKind.Turn, 5));
        await Wait.Until(() => display.Picture is not null);
        Press(runtime, Control.Knob(0));
        await Wait.Until(() => log.Take().Contains("done 1"));
        await Wait.Until(() => display.Picture is null);

        // Other knobs still do their own job, and so does this one where no popup can be shown.
        runtime.Simulate(new(Control.Knob(1), InputKind.Turn, 1));
        await Wait.Until(() => log.Take().Contains("turn 1"));
        display.IsAvailable = false;
        runtime.Simulate(new(Control.Knob(0), InputKind.Turn, 3));
        await Wait.Until(() => log.Take().Contains("turn 3"));
        await host.StopAsync();
    }

    [Fact]
    public Task Another_knob_can_turn_and_the_menu_can_stay_open() => WithDeck(async (runtime, popups, display, log) =>
    {
        Press(runtime, Control.Key(2)); // this key has an action, but its press opens the menu
        await Wait.Until(() => display.Picture is not null);
        Assert.Equal(0, display.Picture!.TimeLeft);
        Turn(runtime, Control.Knob(0), 1);
        await Wait.Until(() => log.Take() is ["turn 1"], because: "only the menu's knob belongs to it");
        Turn(runtime, Control.Knob(1), 3);
        await Task.Delay(1300);
        Assert.True(popups.IsOpen);
        Press(runtime, Control.Knob(1));
        var lines = new List<string>();
        await Wait.Until(() => { lines.AddRange(log.Take()); return lines.Count >= 2; });
        Assert.Equal(["pressed 3", "done 3"], lines);
    });

    [Fact]
    public Task Waiting_chooses_only_after_a_turn() => WithDeck(async (runtime, popups, display, log) =>
    {
        Press(runtime, Control.Key(1));
        Turn(runtime, Control.Knob(0), -1);
        await Wait.Until(() => !popups.IsOpen, because: "the time ran out");
        await Wait.Until(() => display.Picture is null);
        Assert.Equal(["waited -1", "done -1"], log.Take());

        Press(runtime, Control.Key(1));
        await Wait.Until(() => display.Picture is not null);
        await Wait.Until(() => !popups.IsOpen);
        Assert.Equal(["waited 0"], log.Take());
        Assert.Null(display.Picture);
    });

    [Fact]
    public Task Other_input_drops_the_choice() => WithDeck(async (runtime, popups, display, log) =>
    {
        void Open()
        {
            Press(runtime, Control.Key(1));
            Turn(runtime, Control.Knob(0), 1);
            Assert.True(popups.IsOpen);
        }
        Open();
        Press(runtime, Control.Key(1));
        Assert.False(popups.IsOpen, "the same key closes it");
        Open();
        Press(runtime, Control.Key(0));
        Assert.False(popups.IsOpen);
        await Wait.Until(() => log.Take() is ["press"], because: "the other key still does its job");
        Open();
        Press(runtime, Control.Key(3));
        Assert.True(popups.IsOpen, "another menu replaces it");
        runtime.SetLocked(true);
        Assert.False(popups.IsOpen);
        Press(runtime, Control.Key(1));
        Assert.False(popups.IsOpen, "nothing opens while Windows is locked");
        runtime.SetLocked(false);
        Open();
        runtime.Sleep();
        Assert.False(popups.IsOpen);
        runtime.Wake();
        Press(runtime, Control.Key(4));
        Assert.False(popups.IsOpen, "its menu was deleted");
        Open();
        runtime.GoToPage("other");
        Assert.False(popups.IsOpen);
        await Task.Delay(1300);
        Assert.Empty(log.Take());
        Assert.Null(display.Picture);
    });

    /// <summary>The menu's own style, then the opening key's, then the deck's, field by field.</summary>
    [Fact]
    public Task Style_comes_from_the_menu_then_the_key_then_the_deck() => WithDeck(async (runtime, popups, display, log) =>
    {
        async Task<(SKSize Size, SKColor Edge, SKColor Corner)> Open(Control control)
        {
            Press(runtime, control);
            await Wait.Until(() => display.Picture is not null);
            var picture = display.Picture!;
            Press(runtime, control);
            using var bitmap = new SKBitmap((int)picture.Size.Width, (int)picture.Size.Height);
            using (var canvas = new SKCanvas(bitmap))
                picture.Paint(canvas, 1);
            var zoom = picture.Size.Width / (200 + 2 * PopupPicture.Margin);
            return (picture.Size, bitmap.GetPixel((int)(128 * zoom), (int)(28 * zoom)), bitmap.GetPixel((int)(60 * zoom), (int)(100 * zoom)));
        }
        var deck = await Open(Control.Button(0));
        Assert.Equal(new SKColor(255, 0, 0), deck.Corner);
        Assert.Equal(KeyCanvas.Ink, deck.Edge); // cartoon outline
        var key = await Open(Control.Key(1));
        Assert.Equal(deck.Size.Width * 1.5f, key.Size.Width);
        Assert.NotEqual(KeyCanvas.Ink, key.Edge);
        Assert.InRange(key.Corner.Red, 100, 254); // glass, still over the deck's red
        var own = await Open(Control.Key(2));
        Assert.Equal((deck.Size, new SKColor(0, 255, 0)), (own.Size, own.Corner));
    });

    [Fact]
    public Task Own_entries_do_what_a_key_does() => WithDeck(async (runtime, popups, display, log) =>
    {
        Press(runtime, Control.Key(3));
        Turn(runtime, Control.Knob(0), 1);
        Press(runtime, Control.Knob(0));
        await Wait.Until(() => log.Take() is ["press"]);
        await Wait.Until(() => display.Picture is null);

        Press(runtime, Control.Key(3));
        Press(runtime, Control.Knob(0)); // the first entry, without a turn
        await Wait.Until(() => popups.IsOpen && display.Picture is not null, because: "a red flash becomes a message");
        Press(runtime, Control.Key(3));
        Assert.False(popups.IsOpen);
    });

    [Fact]
    public void Toggl_and_songs_are_there_from_the_start()
    {
        var path = Path.Combine(_dir, "seeded.json");
        var fresh = new ProfileDocument(path);
        Assert.Equal(["Capture=capture", "Latest capture=latestCapture", "Pages=pages", "Songs=media", "Toggl=toggl"], Seen(fresh.Profile));

        // An existing profile gets them too, but not a second menu of a kind it has, nor a taken name.
        Assert.Equal(["Capture=capture", "Latest capture=latestCapture", "Pages=pages", "Songs=media", "Work=toggl"], Seen(ProfileJson.Parse("""{ "menus": { "Work": { "show": "toggl" } } }""")));
        Assert.Equal(["Capture=capture", "Latest capture=latestCapture", "Pages=pages", "Songs=media", "Toggl 2=toggl", "toggl=own"], Seen(ProfileJson.Parse("""{ "menus": { "toggl": {} } }""")));

        // They can be renamed, but not deleted; a second one of the kind can.
        File.WriteAllText(path, """{ "pages": { "main": {} } }""");
        var document = new ProfileDocument(path);
        document.RenameMenu("Songs", "Music");
        document.SetMenu("Work", new DeckMenu { Show = "toggl" });
        Assert.Throws<InvalidOperationException>(() => document.DeleteMenu("music"));
        Assert.Throws<InvalidOperationException>(() => document.DeleteMenu("Toggl"));
        document.DeleteMenu("Work");
        document.Save();
        Assert.Equal(["Capture=capture", "Latest capture=latestCapture", "Music=media", "Pages=pages", "Toggl=toggl"], Seen(new ProfileDocument(path).Profile));

        static IEnumerable<string> Seen(Profile profile) => profile.Menus.Select(m => $"{m.Key}={m.Value.Show}").Order(StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Popups_of_the_first_version_become_menus()
    {
        var profile = ProfileJson.Parse("""
            { "menus": { "Songs": {} }, "pages": {
              "a": { "knobs": [ { "action": "media.volume", "popup": { "show": "toggl", "look": "dial", "seconds": 3, "items": [ { "id": "1", "name": "Web Shop" } ] } }, null, { "popup": { "show": "media", "seconds": 2 } } ] },
              "b": { "knobs": [ { "popup": { "show": "toggl", "look": "dial", "seconds": 3, "items": [ { "id": "1", "name": "Web Shop" } ] } } ] } } }
            """);
        Assert.Equal(["Songs", "Toggl", "Songs 2", "Capture", "Latest capture", "Pages"], profile.Menus.Keys);
        Assert.Equal(("Toggl", "Songs 2", "Toggl"), (profile.Pages["a"].Knobs[0]!.Menu, profile.Pages["a"].Knobs[2]!.Menu, profile.Pages["b"].Knobs[0]!.Menu));
        var toggl = profile.FindMenu("TOGGL")!;
        Assert.Equal(("toggl", "dial", 0, 3, "Web Shop"), (toggl.Show, toggl.Look, toggl.Knob, toggl.Seconds, Assert.Single(toggl.Items!).Name));
        Assert.Equal(2, profile.FindMenu("Songs 2")!.Knob);
        Assert.DoesNotContain("popup", JsonSerializer.Serialize(profile.Pages, ProfileJson.Options));
    }

    [Fact]
    public Task Without_a_screen_the_press_stays_normal() => WithDeck(async (runtime, popups, display, log) =>
    {
        display.IsAvailable = false;
        Press(runtime, Control.Knob(0));
        Assert.False(popups.IsOpen);
        await Wait.Until(() => log.Take() is ["press"]);
    });

    [Fact]
    public Task A_failed_choice_is_shown() => WithDeck(async (runtime, popups, display, log) =>
    {
        Press(runtime, Control.Knob(0));
        Turn(runtime, Control.Knob(0), 9);
        Press(runtime, Control.Knob(0));
        await Wait.Until(() => popups.IsOpen && display.Picture is not null, because: "the message is showing");
        Press(runtime, Control.Knob(0)); // closes the message
        Assert.False(popups.IsOpen);
        Assert.Equal(["pressed 9"], log.Take());
    });

    // ---- Toggl ----

    private sealed class FakeToggl : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        public Func<string, string> Answer { get; set; } = _ => "null";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add($"{request.Method} {(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct))}".TrimEnd());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer(request.RequestUri!.AbsolutePath), Encoding.UTF8, "application/json") };
        }
    }

    private static readonly string[] Colors = ["#2da608", "#0b83d9", "#9e5bd9", "#d94182", "#e36a00", "#06a893", "#c9806b", "#465bb3", "#990099", "#c7af14", "#566614"];
    private static readonly string[] Names = ["Web Shop", "Data Editor", "Infrastructure", "Maintenance", "Meetings", "Support", "Design", "Research", "Admin", "Training", "A project with a really long name that has to be cut"];

    private static (TogglService, FakeToggl) Toggl(int projects, int? running = null)
    {
        var fake = new FakeToggl();
        var secrets = new MemorySecretStore();
        secrets.Set(TogglApi.SecretName, "x");
        var service = new TogglService(new TogglApi(new HttpClient(fake), secrets));
        service.SetProjects(Enumerable.Range(0, projects).Select(i => new TogglProject(i + 1, 9, Names[i], Colors[i], true)));
        var now = DateTimeOffset.UtcNow;
        List<TogglEntry> today = [new(1, 9, 2, null, now.AddHours(-5), 7800), new(2, 9, 3, null, now.AddHours(-3), 2700)];
        if (running is { } id)
            today.Insert(0, new(3, 9, id, null, now.AddMinutes(-20), -1));
        service.Apply(today);
        return (service, fake);
    }

    [Fact]
    public async Task Toggl_starts_the_chosen_project()
    {
        var (toggl, fake) = Toggl(5, running: 1);
        var menu = new TogglMenu(toggl);
        Assert.Equal("Web Shop", menu.Selected);
        Assert.Null(menu.Choose(pressed: false));
        Assert.Null(menu.Choose(pressed: true)); // already running: must not stop it

        menu.Turn(1);
        Assert.Equal("Data Editor", menu.Selected);
        menu.Turn(-2);
        Assert.Equal("Stop timer", menu.Selected);
        menu.Turn(1);
        Assert.Equal("Web Shop", menu.Selected);
        Assert.Null(menu.Choose(pressed: false));
        Assert.Empty(fake.Calls);

        menu.Turn(1);
        await menu.Choose(pressed: false)!();
        Assert.Contains(fake.Calls, c => c.StartsWith("POST") && c.Contains("\"project_id\":2"));
    }

    [Fact]
    public void Toggl_with_no_timer_running_takes_the_last_project_on_a_second_press()
    {
        var (toggl, _) = Toggl(5);
        var menu = new TogglMenu(toggl);
        Assert.Equal("Data Editor", menu.Selected); // used today
        Assert.Null(menu.Choose(pressed: false));
        Assert.NotNull(menu.Choose(pressed: true));
        menu.Turn(-1);
        Assert.NotEqual("Stop timer", menu.Selected);
    }

    [Fact]
    public async Task Toggl_shows_only_the_picked_projects_in_their_order()
    {
        MenuPick[] picked = [new("5", "Old name"), new("404", "Deleted"), new("1", "Web Shop"), new("5", "Twice")];
        var (toggl, _) = Toggl(6);
        var menu = new TogglMenu(toggl) { Picks = picked };
        Assert.Equal("Meetings", menu.Selected); // Toggl's current name
        menu.Turn(1);
        Assert.Equal("Web Shop", menu.Selected);
        menu.Turn(1);
        Assert.Equal("Meetings", menu.Selected);

        // Before Toggl has answered, the saved names work, and starting looks up the workspace.
        var (early, fake) = Toggl(0);
        fake.Answer = r => r.EndsWith("/me") ? """{"default_workspace_id":9}""" : "null";
        menu = new TogglMenu(early) { Picks = picked };
        Assert.Equal("Old name", menu.Selected);
        await menu.Choose(pressed: true)!();
        Assert.Contains(fake.Calls, c => c.StartsWith("POST") && c.Contains("\"project_id\":5") && c.Contains("\"workspace_id\":9"));

        Assert.Null(new TogglMenu(toggl) { Picks = [new("404", "Deleted")] }.Selected);
        var id = toggl.RecentProjects[1].Id.ToString();
        var named = new TogglMenu(toggl) { Picks = [new(id, "x") { Label = "Mine" }, new(toggl.RecentProjects[0].Id.ToString(), "y") { Hidden = true }] };
        Assert.Equal("Mine", named.Selected);
        named.Turn(1);
        Assert.Equal("Mine", named.Selected); // the hidden one isn't there
        named = new TogglMenu(toggl) { Others = true, Picks = [new(id, "x") { Label = "Mine" }] };
        Assert.Equal("Mine", named.Selected);
        named.Turn(1);
        Assert.Equal(toggl.RecentProjects[0].Name, named.Selected);
    }

    [Theory]
    [InlineData("Web Shop", "WS")]
    [InlineData("Admin", "A")]
    [InlineData("data-editor v2", "DE")]
    [InlineData("🎵", "?")]
    public void Dial_shows_initials(string name, string initials) => Assert.Equal(initials, ChoiceMenu.Initials(name));

    // ---- songs ----

    private sealed class FakeSource(params MediaTrack[] tracks) : IMediaSource
    {
        public List<string> Skips { get; } = [];
        public event Action? Changed { add { } remove { } }
        public Task<IReadOnlyList<MediaTrack>> ReadAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<MediaTrack>>(tracks);
        public Task<bool> SkipAsync(string app, bool next) { Skips.Add($"{app} {(next ? "next" : "previous")}"); return Task.FromResult(true); }
        public void Dispose() { }
    }

    private static async Task<(SongMenu, FakeSource)> Songs(params MediaTrack[] tracks)
    {
        var source = new FakeSource(tracks);
        var service = new NowPlayingService(() => source);
        await service.RefreshAsync(CancellationToken.None);
        return (new SongMenu(service), source);
    }

    [Fact]
    public async Task Songs_skip_once_per_flick_in_the_app_that_is_playing()
    {
        var (menu, source) = await Songs(new MediaTrack("chrome", "Video", "", false), new MediaTrack("spotifast", "Low Tide", "Nora Vale", true));
        menu.Turn(1);
        menu.Turn(1);
        menu.Turn(1);
        await menu.LastSkip;
        Assert.Equal(["spotifast next"], source.Skips);
        await Task.Delay((int)SongMenu.SkipGapMs + 60);
        menu.Turn(-1);
        await menu.LastSkip;
        Assert.Equal(["spotifast next", "spotifast previous"], source.Skips);
        Assert.Null(menu.Choose(pressed: true));
    }

    // ---- drawing ----

    private static byte[] Png(PopupMenu menu, float timeLeft = 0.7f, bool confirmed = false, float scale = 2)
    {
        var picture = new PopupPicture(menu.Size, menu.Round, 1, timeLeft, confirmed, menu.Draw);
        using var surface = SKSurface.Create(new SKImageInfo((int)(picture.Size.Width * scale), (int)(picture.Size.Height * scale)));
        picture.Paint(surface.Canvas, scale);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private const string WorkMenu = """
        { "icon": "briefcase", "color": "#fbbf24", "entries": [
          { "action": "system.launch", "settings": { "path": "C:\\\\Program Files\\\\Code\\\\Code.exe", "label": "Code editor", "icon": "code", "color": "#38bdf8" } },
          { "action": "system.url", "settings": { "path": "https://example.com", "label": "Team board", "icon": "globe" } },
          { "action": "system.script", "settings": { "script": "npm start", "label": "Start test server" } },
          { "action": "system.hotkey", "settings": { "keys": ["Ctrl+Shift+M"], "label": "Mute call", "icon": "mic-off", "color": "#f87171" } },
          { "action": "toggl.switch", "settings": { "projectId": 1, "projectName": "Web Shop", "projectColor": "#2da608" } },
          { "action": "deck.page", "settings": { "page": "media" } } ] }
        """;

    /// <summary>Every state draws; with DOCKHAND_SCREENSHOTS set they also go into one image.</summary>
    [Fact]
    public async Task Every_state_draws()
    {
        var shots = new List<byte[]>();
        foreach (var look in new[] { ChoiceMenu.List, ChoiceMenu.Dial })
        {
            foreach (var (projects, running, turn) in new[] { (5, (int?)1, 2), (11, (int?)1, 1), (2, null, 0), (0, null, 0) })
            {
                var menu = new TogglMenu(Toggl(projects, running).Item1) { Look = look };
                menu.Turn(turn);
                shots.Add(Png(menu, confirmed: projects == 11));
            }
        }
        foreach (var look in new[] { ChoiceMenu.List, ChoiceMenu.Dial })
            shots.Add(new ActionCatalogView().Preview("Work", JsonSerializer.Deserialize<DeckMenu>(WorkMenu, ProfileJson.Options)! with { Look = look })!);
        var song = new MediaTrack("spotifast", "Glass Lanterns", "Nora Vale", true) { Cover = NowPlayingTests.Cover(), Position = TimeSpan.FromSeconds(80), Length = TimeSpan.FromSeconds(200) };
        var (playing, _) = await Songs(song);
        playing.Turn(1);
        shots.Add(Png(playing));
        shots.Add(Png((await Songs(song with { Cover = null, Title = "A very long song title that never ends and goes on", Length = TimeSpan.Zero })).Item1));
        shots.Add(Png((await Songs()).Item1));
        Assert.Equal(shots.Count, shots.Select(Convert.ToBase64String).Distinct().Count());

        if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is not { Length: > 0 } output)
            return;
        Directory.CreateDirectory(output);
        using var sheet = SKSurface.Create(new SKImageInfo(3120, 2700));
        sheet.Canvas.Clear(new SKColor(0x33, 0x55, 0x66));
        for (var i = 0; i < shots.Count; i++)
        {
            using var image = SKImage.FromEncodedData(shots[i]);
            sheet.Canvas.DrawImage(image, i < 10 ? i % 4 * 780 : (i - 10) * 1000, i < 10 ? i / 4 * 710 : 2140);
        }
        using var all = sheet.Snapshot();
        using var png = all.Encode(SKEncodedImageFormat.Png, 100);
        await File.WriteAllBytesAsync(Path.Combine(output, "menus.png"), png.ToArray());
    }

    /// <summary>All menus in the three looks; with DOCKHAND_SCREENSHOTS set they also go into one image.</summary>
    [Fact]
    public async Task Menus_draw_in_every_look()
    {
        var song = new MediaTrack("spotifast", "Glass Lanterns", "Nora Vale", true) { Cover = NowPlayingTests.Cover(), Position = TimeSpan.FromSeconds(80), Length = TimeSpan.FromSeconds(200) };
        using var catalog = new ActionCatalogView();
        var work = JsonSerializer.Deserialize<DeckMenu>(WorkMenu, ProfileJson.Options)!;
        const float scale = 2;
        using var sheet = SKSurface.Create(new SKImageInfo(3080, 2160));
        using (var back = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(3080, 2160), [new SKColor(0x1F, 0x5A, 0x78), new SKColor(0x3F, 0x8F, 0x86), new SKColor(0xC9, 0xA8, 0x6A)], SKShaderTileMode.Clamp) })
            sheet.Canvas.DrawPaint(back);
        var seen = new HashSet<string>();
        var y = 20f;
        foreach (var preset in new[] { KeyStyle.Modern, KeyStyle.Glass, KeyStyle.Cartoon })
        {
            var own = catalog.Create("Work", work);
            own.Turn(2);
            var dial = new TogglMenu(Toggl(5, 1).Item1) { Look = ChoiceMenu.Dial };
            dial.Turn(1);
            var (songs, _) = await Songs(song);
            var x = 20f;
            foreach (var (menu, accent) in new (PopupMenu, string)[] { (own, "#fbbf24"), (catalog.Create("Work", work with { Look = "dial" }), "#fbbf24"), (dial, "#e57cd8"), (songs, "#4ade80") })
            {
                var picture = new PopupPicture(menu.Size, menu.Round, 1, 0.7f, false, menu.Draw, new KeyStyle { Preset = preset }, KeyCanvas.Color(accent));
                using var one = SKSurface.Create(new SKImageInfo((int)(picture.Size.Width * scale), (int)(picture.Size.Height * scale)));
                picture.Paint(one.Canvas, scale);
                using var image = one.Snapshot();
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                Assert.True(seen.Add(Convert.ToBase64String(data.ToArray())));
                sheet.Canvas.DrawImage(image, x, y);
                x += picture.Size.Width * scale - 40;
            }
            y += 710;
        }
        if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is not { Length: > 0 } output)
            return;
        using var all = sheet.Snapshot();
        using var png = all.Encode(SKEncodedImageFormat.Png, 100);
        await File.WriteAllBytesAsync(Path.Combine(output, "menu-styles.png"), png.ToArray());
    }

    /// <summary>Windows only: the real window opens in front without taking the focus, and closes again.</summary>
    [Fact]
    public async Task Overlay_window_shows_and_hides()
    {
        if (!OperatingSystem.IsWindows())
            return;
        using var overlay = new Dockhand.Host.Tray.PopupOverlay(NullLogger<Dockhand.Host.Tray.PopupOverlay>.Instance);
#pragma warning disable CA1416 // only reached on Windows; the analyzer can't see that inside a lambda
        Func<IntPtr> window = () => overlay.Window;
#pragma warning restore CA1416
        var menu = new TogglMenu(Toggl(5, 1).Item1);
        overlay.Show(new PopupPicture(menu.Size, menu.Round, 1, 1, false, menu.Draw));
        await Wait.Until(() => IsWindowVisible(window()), because: "the popup is on the screen");
        Assert.NotEqual(overlay.Window, GetForegroundWindow());
        Assert.True(GetWindowRect(overlay.Window, out var r));
        Assert.True(r.Right - r.Left >= menu.Size.Width && r.Bottom - r.Top >= menu.Size.Height);
        overlay.Hide();
        await Wait.Until(() => !IsWindowVisible(window()), because: "the popup is gone");
        menu.Look = ChoiceMenu.Dial;
        overlay.Show(new PopupPicture(menu.Size, menu.Round, 1, 1, false, menu.Draw)); // another size
        await Wait.Until(() => IsWindowVisible(window()));
        Assert.True(overlay.IsAvailable);
    }

    /// <summary>Windows only, everything real but the USB device: pressing a knob puts the menu's pixels on the screen.</summary>
    [Theory]
    [InlineData("own")]
    [InlineData("toggl")]
    [InlineData("media")]
    [InlineData("toggl", "toggl.knob")]
    public async Task A_knob_press_on_the_deck_puts_the_menu_on_the_screen(string show, string? action = null)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, $$"""
            { "menus": { "Mine": { "show": "{{show}}", "knob": 1, "seconds": 0, "style": { "preset": "modern", "background": "#ff00ff" } } },
              "pages": { "main": { "knobs": [ { "action": "media.volume" }, {{(action is null ? "{ \"action\": \"media.volume\", \"menu\": \"Mine\" }" : $"{{ \"action\": \"{action}\" }}")}} ] } } }
            """);
        var device = new FakeDeviceSource(DeviceModels.Find(0x0300, 0x3002)!);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_dir, "data")), device);
        builder.Services.AddBuiltInActions();
        builder.Services.AddSingleton<IPopupDisplay, Dockhand.Host.Tray.PopupOverlay>();
        using var host = builder.Build();
        await host.StartAsync();
        await Wait.Until(() => device.Stream is not null);
        var popups = host.Services.GetRequiredService<PopupMenus>();
#pragma warning disable CA1416 // only reached on Windows
        var overlay = (Dockhand.Host.Tray.PopupOverlay)host.Services.GetRequiredService<IPopupDisplay>();
        bool Pink()
        {
            if (!GetWindowRect(overlay.Window, out var r) || r.Right - r.Left < 100)
                return false;
            var screen = GetDC(IntPtr.Zero);
            try
            {
                // Along a line near the top edge, where no text is.
                var pixel = GetPixel(screen, (r.Left + r.Right) / 2, r.Top + (int)((r.Bottom - r.Top) * 0.14));
                return (pixel & 0xFF) > 230 && (pixel >> 8 & 0xFF) < 30 && (pixel >> 16 & 0xFF) > 230;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screen);
            }
        }
        device.Stream!.Press(0x35);
        device.Stream.Press(0x35, 0);
        await Wait.Until(() => popups.IsOpen, because: "the press opened it");
        await Wait.Until(Pink, because: "its colour is on the screen");
        await Task.Delay(500);
        Assert.True(popups.IsOpen);
        Assert.True(Pink(), "it stays");
        popups.Cancel();
        await Wait.Until(() => !IsWindowVisible(overlay.Window), because: "closed");
#pragma warning restore CA1416
        await host.StopAsync();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    // ---- editor ----

    private async Task WithEditor(string profile, Func<MainWindow, EditorSession, Func<Task>, Task> test, ActionCatalogView? catalog = null, int height = 1080)
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, profile);
        await HeadlessApp.Session.Dispatch(async () =>
        {
            using var session = new EditorSession(new DeckPaths(path, Path.Combine(_dir, "data")), catalog,
                new Dockhand.Core.Remote.DeckClient("dockhand-test-" + Guid.NewGuid().ToString("N")));
            var window = new MainWindow(session) { Width = 1180, Height = height };
            window.Show();
            await test(window, session, async () =>
            {
                for (var i = 0; i < 6; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            });
            window.Close();
            return true; // makes this Dispatch<T>, which waits for the async body
        }, CancellationToken.None);
    }

    private static T Find<T>(MainWindow window, string name) where T : Avalonia.Controls.Control =>
        window.GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);

    private static Button Tile(MainWindow window, string kind, string id) => Find<Button>(window, $"Tile_{kind}_{id}");

    private static void Click(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private static void Shot(MainWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } output)
            window.CaptureRenderedFrame()!.Save(Path.Combine(output, name));
    }

    /// <summary>Clicks ↑, ↓ or ✕ (0–2) in a row of a list.</summary>
    private static void Tool(MainWindow window, string list, int row, int button) =>
        Click(Find<StackPanel>(window, list).Children.OfType<Grid>().ElementAt(row).Children.OfType<Button>().TakeLast(3).ElementAt(button));

    [Fact]
    public Task Editor_builds_a_menu_and_opens_it_from_a_key() => WithEditor(
        """{ "startPage": "main", "pages": { "main": { "keys": [ { "action": "info.clock" } ], "knobs": [ { "action": "media.volume" } ] }, "media": {} } }""",
        async (window, session, settle) =>
    {
        async Task Pick(string box, int index)
        {
            Find<ComboBox>(window, box).SelectedIndex = index;
            await settle();
        }
        async Task Add(string action)
        {
            Click(Tile(window, "Action", session.Catalog.Registry.All.Single(a => a.DisplayName == action).Id));
            await settle();
        }
        DeckMenu Menu(string name) => session.MenuOf(name)!;

        // A menu made for an empty key shows right away.
        session.Select(Control.Key(1));
        await settle();
        Assert.False(session.Document.Dirty);
        session.AddMenu(Control.Key(1)); // what dropping "New menu" on it does
        await settle();
        Assert.Equal("Menu", session.EditingMenu);
        Assert.Equal("Menu", session.SlotOf(Control.Key(1))!.Menu);
        session.Undo();
        Assert.Null(session.SlotOf(Control.Key(1)));
        Assert.Equal(["Toggl", "Songs", "Capture", "Latest capture", "Pages"], session.Menus); // the ready-made ones
        session.Redo();
        session.EditMenu("Menu");
        await settle();

        var name = Find<TextBox>(window, "MenuName");
        name.Text = "Work";
        name.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
        await settle();
        Assert.Equal("Work", session.SlotOf(Control.Key(1))!.Menu);

        await Add("Open website");
        var form = Find<StackPanel>(window, "MenuEntryForm");
        form.GetLogicalDescendants().OfType<TextBox>().Single(b => b.Name == "Field_label").Text = "Team board";
        await settle();
        Assert.Same(form, Find<StackPanel>(window, "MenuEntryForm")); // typing doesn't rebuild the form
        await Add("PowerShell script");
        await Add("Go to page");
        Assert.DoesNotContain(session.Catalog.ForMenus, r => r.Id is "deck.toggle" or "info.clock" or "media.volume");
        string[] Entries() => [.. (Menu("Work").Entries ?? []).Select(e => session.Catalog.FaceOf(e).Face.Label)];
        Assert.Equal(["Team board", "PowerShell script", "Next page"], Entries().Select(e => e == "Script" ? "PowerShell script" : e));
        Find<Button>(window, "Grip_2").RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Up });
        await settle();
        Assert.Equal("Next page", Entries()[1]);
        Click(Find<StackPanel>(window, "MenuEntries").Children.OfType<Grid>().ElementAt(2).Children.OfType<Button>().Last());
        await settle();
        Assert.Equal(["Team board", "Next page"], Entries());

        await Pick("MenuLook", 1);
        await Pick("MenuKnob", 2);
        await Pick("MenuSeconds", 5);
        Assert.Equal(("dial", 2, 0), (Menu("Work").Look, Menu("Work").Knob, Menu("Work").Seconds));

        // The menu's own look; the preview follows.
        var before = session.Catalog.Preview("Work", Menu("Work"), session.StyleBehind("Work"));
        var preset = window.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.ItemsSource is IEnumerable<string> s && s.Contains(KeyStyle.Cartoon));
        preset.SelectedItem = KeyStyle.Cartoon;
        await settle();
        Assert.Equal(KeyStyle.Cartoon, Menu("Work").Style!.Preset);
        Assert.NotEqual(before, session.Catalog.Preview("Work", Menu("Work"), session.StyleBehind("Work")));
        preset.SelectedIndex = 0;
        await settle();
        Assert.Null(Menu("Work").Style);
        session.SetStyle(Control.Key(1), JsonSerializer.SerializeToElement(new { preset = "glass" }));
        Assert.Equal(KeyStyle.Glass, session.StyleBehind("Work")!.Preset);

        // Renaming a page follows into entries.
        session.ChangeMenu("Work", m => m with { Entries = [.. m.Entries!, new Slot { Action = "deck.page", Settings = JsonSerializer.SerializeToElement(new { page = "media" }) }] });
        session.SelectPage("media");
        session.RenamePage("music");
        Assert.Equal("music", Menu("Work").Entries![2].Settings!.Value.GetProperty("page").GetString());
        session.SelectPage("main");

        // Other controls open it too, and keep their action.
        session.Select(Control.Knob(0));
        await settle();
        session.EditMenu("Work");
        await settle();
        Click(Find<Button>(window, "OpenWithSelected"));
        session.Select(Control.Knob(0));
        await settle();
        Assert.Equal(("media.volume", "Work"), (session.SlotOf(Control.Knob(0))!.Action, session.SlotOf(Control.Knob(0))!.Menu));
        session.SetAction(Control.Knob(0), null);
        Assert.Equal("Work", MainWindow.Summary(session, Control.Knob(0)));
        Assert.True(session.CanMove(Control.Knob(0), Control.Key(3)));
        Assert.Equal(2, session.Document.OpenersOf("work").Count);
        var saved = ProfileJson.Parse(session.Document.Serialize());
        Assert.Equal(DeckMenu.KeyOf(Menu("Work")), DeckMenu.KeyOf(saved.FindMenu("Work")));

        // Deleting frees the controls, and undo brings everything back.
        session.SetMenu(Control.Key(0), "Work");
        session.EditMenu("Work");
        await settle();
        Click(Find<Button>(window, "DeleteMenu"));
        Assert.NotNull(session.MenuOf("Work")); // the first click only asks
        Click(Find<Button>(window, "DeleteMenu"));
        await settle();
        Assert.Null(session.SlotOf(Control.Key(1)));
        Assert.Null(session.SlotOf(Control.Key(0))!.Menu);
        Assert.Equal("info.clock", session.SlotOf(Control.Key(0))!.Action);
        session.Undo();
        Assert.Equal(3, session.Document.OpenersOf("Work").Count);
        await settle();
        Click(Find<Button>(window, "ShelfMenus"));
        await settle();
        Click(Tile(window, "Menu", "Work"));
        await settle();
        Assert.Equal("Work", session.EditingMenu);
        session.AddMenu();
        Assert.Throws<InvalidOperationException>(() => session.RenameMenu("Menu", "work"));
    });

    [Fact]
    public Task Editor_shows_menus() => WithEditor(
        $$"""
        { "startPage": "main", "menus": { "Work": {{WorkMenu}}, "Toggl": { "show": "toggl", "look": "dial" }, "Songs": { "show": "media" } },
          "pages": { "main": { "keys": [ { "menu": "Work" }, { "menu": "Toggl" }, { "menu": "Songs" }, { "action": "info.clock", "menu": "Work" }, { "action": "system.screenshot" } ],
                               "buttons": [ { "action": "deck.page", "settings": { "page": "previous" } }, { "action": "deck.page", "settings": { "page": "home" } }, { "action": "deck.page" } ],
                               "knobs": [ { "action": "deck.brightness" }, { "action": "media.volume" }, { "menu": "Songs" } ] } } }
        """,
        async (window, session, settle) =>
    {
        session.Select(Control.Key(0));
        await settle();
        Shot(window, "editor-menu-key.png");
        session.EditMenu("Work");
        await settle();
        Assert.True(Find<Image>(window, "MenuPreview").IsVisible);
        Assert.False(session.Document.Dirty);
        Shot(window, "editor-menu.png");
        Click((Button)Find<StackPanel>(window, "MenuEntries").Children.OfType<Grid>().First().Children[1]);
        await settle();
        Assert.NotNull(Find<StackPanel>(window, "MenuEntryForm"));
        Assert.False(session.Document.Dirty, "opening a form is not an edit");
        Find<StackPanel>(window, "MenuEntryForm").GetLogicalAncestors().OfType<ScrollViewer>().Last().Offset = new Avalonia.Vector(0, 420);
        await settle();
        Shot(window, "editor-menu-entry.png");
        session.ChangeMenu("Work", m => m with { Style = new KeyStyle { Preset = KeyStyle.Cartoon } });
        session.Select(Control.Key(0));
        session.EditMenu("Work");
        await settle();
        Find<Button>(window, "DeleteMenu").GetLogicalAncestors().OfType<ScrollViewer>().Last().Offset = new Avalonia.Vector(0, 5000);
        await settle();
        Shot(window, "editor-menu-style.png");
        Find<Button>(window, "DeleteMenu").GetLogicalAncestors().OfType<ScrollViewer>().Last().Offset = new Avalonia.Vector(0, 250);
        await settle();
        Shot(window, "editor-menu-cartoon.png");
    }, height: 1000);

    [Fact]
    public Task Editor_arranges_a_ready_made_menu() => WithEditor("""{ "startPage": "main", "pages": { "main": { "keys": [ { "menu": "Capture" } ] } } }""",
        async (window, session, settle) =>
    {
        string[] Seen() => [.. (session.MenuOf("Capture")!.Items ?? []).Select(i => (i.Hidden ? "-" : "") + (i.Label ?? i.Name))];
        async Task Use(string button)
        {
            Click(Find<Button>(window, button));
            await settle();
        }
        session.EditMenu("Capture");
        await settle();
        Assert.False(Find<Button>(window, "DeleteMenu").IsVisible);
        Assert.False(Find<Button>(window, "ResetPicks").IsVisible);
        Assert.False(session.Document.Dirty);
        Assert.True(Find<StackPanel>(window, "MenuPicks").Children.Count >= 7);

        Find<Button>(window, "Grip_1").RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Up });
        await settle();
        await Use("Hide_3");
        await Use("Pick_1");
        var label = Find<TextBox>(window, "PickLabel");
        label.Text = "Snip";
        await settle();
        Assert.Same(label, Find<TextBox>(window, "PickLabel")); // typing doesn't rebuild it
        Assert.Equal(["GIF", "Snip", "MP4", "-Window", "Whole screen"], Seen().Take(5));
        Shot(window, "editor-menu-capture.png");
        void Key(Avalonia.Input.Key key) => Find<TextBox>(window, "PickLabel").RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = key });
        Key(Avalonia.Input.Key.Enter);
        await settle();
        Assert.DoesNotContain(window.GetLogicalDescendants().OfType<TextBox>(), b => b.Name == "PickLabel");
        Assert.True(Find<Button>(window, "Pick_1").IsVisible);

        await Use("Pick_1"); // Esc brings back what it was called before
        Find<TextBox>(window, "PickLabel").Text = "Other";
        await settle();
        Assert.Equal("Other", Seen()[1]);
        Key(Avalonia.Input.Key.Escape);
        await settle();
        Assert.Equal("Snip", Seen()[1]);
        await Use("Pick_1"); // empty is the original name
        Find<TextBox>(window, "PickLabel").Text = "";
        await settle();
        Find<TextBox>(window, "MenuName").Focus();
        await settle();
        Assert.Equal(["GIF", "Screenshot", "MP4", "-Window"], Seen().Take(4));
        await Use("ResetPicks");
        Assert.Null(session.MenuOf("Capture")!.Items);

        session.EditMenu("Songs");
        await settle();
        Assert.DoesNotContain(window.GetLogicalDescendants().OfType<StackPanel>(), p => p.Name == "MenuPicks");
    }, height: 1000);

    [Fact]
    public Task Editor_picks_and_orders_projects()
    {
        var fake = new FakeToggl
        {
            Answer = _ => JsonSerializer.Serialize(Enumerable.Range(0, 6).Select(i => new TogglProject(i + 1, 9, Names[i], Colors[i], true))),
        };
        var secrets = new MemorySecretStore();
        secrets.Set(TogglApi.SecretName, "x");
        var catalog = new ActionCatalogView(s => s.AddHttpClient<TogglApi>().ConfigurePrimaryHttpMessageHandler(() => fake), secrets);
        return WithEditor("""{ "startPage": "main", "menus": { "Toggl": { "show": "toggl", "items": [ { "id": "3", "name": "Infrastructure", "color": "#9e5bd9" } ] } }, "pages": { "main": {} } }""",
            async (window, session, settle) =>
        {
            string[] Picked() => [.. (session.MenuOf("Toggl")!.Items ?? []).Select(i => i.Name)];
            async Task Add(string name)
            {
                var add = Find<ComboBox>(window, "MenuPickAdd");
                add.SelectedItem = ((IEnumerable<SettingOption>)add.ItemsSource!).Single(o => o.Name == name);
                await settle();
            }
            async Task Use(string button)
            {
                Click(Find<Button>(window, button));
                await settle();
            }
            async Task Up(int row)
            {
                Find<Button>(window, $"Grip_{row}").RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Up });
                await settle();
            }
            session.EditMenu("Toggl");
            await settle();
            Assert.False(session.Document.Dirty);
            Assert.False(Find<Button>(window, "DeleteMenu").IsVisible, "ready-made menus stay");
            Assert.DoesNotContain(window.GetLogicalDescendants().OfType<ComboBox>(), c => c.Name == "MenuShow");
            Assert.DoesNotContain((IEnumerable<SettingOption>)Find<ComboBox>(window, "MenuPickAdd").ItemsSource!, o => o.Name == "Infrastructure");
            await Add("Web Shop");
            await Add("Meetings");
            Assert.Equal(["Infrastructure", "Web Shop", "Meetings"], Picked());
            await Up(2);
            Assert.Equal(["Infrastructure", "Meetings", "Web Shop"], Picked());
            await Up(1);
            Assert.Equal(["Meetings", "Infrastructure", "Web Shop"], Picked());
            Shot(window, "editor-menu-toggl.png");

            // Changing the look keeps the list.
            Find<ComboBox>(window, "MenuLook").SelectedIndex = 1;
            await settle();
            Assert.Equal(["Meetings", "Infrastructure", "Web Shop"], Picked());
            await Use("Remove_0");
            await Use("Remove_0");
            await Use("Remove_0");
            Assert.Null(session.MenuOf("Toggl")!.Items); // empty = all
            session.Undo();
            await settle();
            Assert.Equal(["Web Shop"], Picked());
            Assert.Single(Find<StackPanel>(window, "MenuPicks").Children);

            // A name of its own, hidden, and the other projects after it.
            await Use("Pick_0");
            Find<TextBox>(window, "PickLabel").Text = "Shop";
            await settle();
            await Use("Hide_0");
            Find<ToggleSwitch>(window, "PickOthers").IsChecked = true;
            await settle();
            Assert.Equal(("Shop", true, true), (session.MenuOf("Toggl")!.Items![0].Label, session.MenuOf("Toggl")!.Items![0].Hidden, session.MenuOf("Toggl")!.Others));
            Assert.Single(fake.Calls);
        }, catalog);
    }

    public void Dispose()
    {
        // a render may still be writing its cached frame when the test ends
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
