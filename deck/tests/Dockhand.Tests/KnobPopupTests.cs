#pragma warning disable CS0618 // Bitmap.Save(string): the simple overload is enough for test screenshots
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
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

/// <summary>Press a knob, turn, press again or wait.</summary>
public sealed class KnobPopupTests : IDisposable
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

    public sealed class TestMenu(Log log) : KnobMenu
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

    private async Task WithDeck(Func<DeckRuntime, KnobPopups, FakeDisplay, Log, Task> test)
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, """
            { "startPage": "main", "pages": {
              "main": { "keys": [ { "action": "test.knob" } ],
                        "knobs": [ { "action": "test.knob", "popup": { "show": "test", "seconds": 1 } }, { "action": "test.knob" }, { "popup": { "show": "test", "seconds": 1 } } ] },
              "other": {} } }
            """);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var display = new FakeDisplay();
        builder.Services.AddSingleton<IPopupDisplay>(display);
        builder.Services.AddSingleton<Log>();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_dir, "data")), new FakeDeviceSource(DeviceModels.Find(0x0300, 0x3002)!));
        builder.Services.AddDeckAction<TestKnob>("test.knob");
        builder.Services.AddKnobMenu<TestMenu>("test", "Test", "");
        using var host = builder.Build();
        await host.StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        await Wait.Until(() => runtime.Model is not null);
        await test(runtime, host.Services.GetRequiredService<KnobPopups>(), display, host.Services.GetRequiredService<Log>());
        await host.StopAsync();
    }

    private static void Press(DeckRuntime runtime, Control control)
    {
        runtime.Simulate(new InputEvent(control, InputKind.Down));
        runtime.Simulate(new InputEvent(control, InputKind.Up));
    }

    private static void Turn(DeckRuntime runtime, Control control, int delta) => runtime.Simulate(new InputEvent(control, InputKind.Turn, delta));

    [Fact]
    public Task Press_opens_turn_moves_and_a_second_press_chooses() => WithDeck(async (runtime, popups, display, log) =>
    {
        var knob = Control.Knob(0);
        Turn(runtime, knob, 1);
        await Wait.Until(() => log.Take() is ["turn 1"], because: "turning does its normal job until the popup is open");

        Press(runtime, knob);
        Assert.True(popups.IsOpen);
        await Wait.Until(() => display.Picture is not null);
        Turn(runtime, knob, 1);
        Turn(runtime, knob, 1);
        Press(runtime, knob);
        Assert.False(popups.IsOpen);
        var lines = new List<string>();
        await Wait.Until(() => { lines.AddRange(log.Take()); return lines.Count == 2; });
        Assert.Equal(["pressed 2", "done 2"], lines); // and no "press": the popup replaces it
        await Wait.Until(() => display.Picture is null, because: "closed after the frame lit up");

        Press(runtime, Control.Knob(1));
        await Wait.Until(() => log.Take() is ["press"], because: "a knob without a popup is unchanged");
    });

    [Fact]
    public Task Waiting_chooses_only_after_a_turn() => WithDeck(async (runtime, popups, display, log) =>
    {
        // A knob with nothing but a popup works too.
        var knob = Control.Knob(2);
        Press(runtime, knob);
        Turn(runtime, knob, -1);
        await Wait.Until(() => !popups.IsOpen, because: "the time ran out");
        await Wait.Until(() => display.Picture is null);
        Assert.Equal(["waited -1", "done -1"], log.Take());

        Press(runtime, knob);
        await Wait.Until(() => display.Picture is not null);
        var opened = Environment.TickCount64;
        await Wait.Until(() => !popups.IsOpen);
        Assert.InRange(Environment.TickCount64 - opened, 1500, 5000); // twice the setting before the first turn
        Assert.Equal(["waited 0"], log.Take());
        Assert.Null(display.Picture);
    });

    [Fact]
    public Task Other_input_drops_the_choice() => WithDeck(async (runtime, popups, display, log) =>
    {
        var knob = Control.Knob(0);
        void Open()
        {
            Press(runtime, knob);
            Turn(runtime, knob, 1);
            Assert.True(popups.IsOpen);
        }
        Open();
        Press(runtime, Control.Key(0));
        Assert.False(popups.IsOpen);
        await Wait.Until(() => log.Take() is ["press"], because: "the key still does its job");
        Open();
        runtime.SetLocked(true);
        Assert.False(popups.IsOpen);
        Press(runtime, knob);
        Assert.False(popups.IsOpen, "nothing opens while Windows is locked");
        runtime.SetLocked(false);
        Open();
        runtime.GoToPage("other");
        Assert.False(popups.IsOpen);
        await Task.Delay(1300);
        Assert.Empty(log.Take());
        Assert.Null(display.Picture);
    });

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
        KnobPopupItem[] picked = [new("5", "Old name"), new("404", "Deleted"), new("1", "Web Shop"), new("5", "Twice")];
        var (toggl, _) = Toggl(6);
        var menu = new TogglMenu(toggl) { Only = picked };
        Assert.Equal("Meetings", menu.Selected); // Toggl's current name
        menu.Turn(1);
        Assert.Equal("Web Shop", menu.Selected);
        menu.Turn(1);
        Assert.Equal("Meetings", menu.Selected);

        // Before Toggl has answered, the saved names work, and starting looks up the workspace.
        var (early, fake) = Toggl(0);
        fake.Answer = r => r.EndsWith("/me") ? """{"default_workspace_id":9}""" : "null";
        menu = new TogglMenu(early) { Only = picked };
        Assert.Equal("Old name", menu.Selected);
        await menu.Choose(pressed: true)!();
        Assert.Contains(fake.Calls, c => c.StartsWith("POST") && c.Contains("\"project_id\":5") && c.Contains("\"workspace_id\":9"));

        Assert.Null(new TogglMenu(toggl) { Only = [new("404", "Deleted")] }.Selected);
    }

    [Theory]
    [InlineData("Web Shop", "WS")]
    [InlineData("Admin", "A")]
    [InlineData("data-editor v2", "DE")]
    [InlineData("🎵", "?")]
    public void Dial_shows_initials(string name, string initials) => Assert.Equal(initials, TogglMenu.Initials(name));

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

    private static byte[] Png(KnobMenu menu, float timeLeft = 0.7f, bool confirmed = false, float scale = 2)
    {
        var picture = new PopupPicture(menu.Size, menu.Round, 1, timeLeft, confirmed, menu.Draw);
        using var surface = SKSurface.Create(new SKImageInfo((int)(picture.Size.Width * scale), (int)(picture.Size.Height * scale)));
        picture.Paint(surface.Canvas, scale);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Every state draws; with DOCKHAND_SCREENSHOTS set they also go into one image.</summary>
    [Fact]
    public async Task Every_state_draws()
    {
        var shots = new List<byte[]>();
        foreach (var look in new[] { TogglMenu.List, TogglMenu.Dial })
        {
            foreach (var (projects, running, turn) in new[] { (5, (int?)1, 2), (11, (int?)1, 1), (2, null, 0), (0, null, 0) })
            {
                var menu = new TogglMenu(Toggl(projects, running).Item1) { Look = look };
                menu.Turn(turn);
                shots.Add(Png(menu, confirmed: projects == 11));
            }
        }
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
        using var sheet = SKSurface.Create(new SKImageInfo(3120, 2000));
        sheet.Canvas.Clear(new SKColor(0x33, 0x55, 0x66));
        for (var i = 0; i < shots.Count; i++)
        {
            using var image = SKImage.FromEncodedData(shots[i]);
            sheet.Canvas.DrawImage(image, i < 8 ? i % 4 * 780 : (i - 8) * 1000, i < 8 ? i / 4 * 710 : 1430);
        }
        using var all = sheet.Snapshot();
        using var png = all.Encode(SKEncodedImageFormat.Png, 100);
        await File.WriteAllBytesAsync(Path.Combine(output, "knob-popups.png"), png.ToArray());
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
        menu.Look = TogglMenu.Dial;
        overlay.Show(new PopupPicture(menu.Size, menu.Round, 1, 1, false, menu.Draw)); // another size
        await Wait.Until(() => IsWindowVisible(window()));
        Assert.True(overlay.IsAvailable);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    // ---- editor ----

    [Fact]
    public async Task Editor_sets_what_a_press_opens()
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, """{ "startPage": "main", "pages": { "main": { "keys": [ { "action": "info.clock" } ], "knobs": [ { "action": "media.volume" } ] } } }""");
        await HeadlessApp.Session.Dispatch(async () =>
        {
            using var session = new EditorSession(new DeckPaths(path, Path.Combine(_dir, "data")), null,
                new Dockhand.Core.Remote.DeckClient("dockhand-test-" + Guid.NewGuid().ToString("N")));
            var window = new MainWindow(session) { Width = 1180, Height = 860 };
            window.Show();
            async Task Settle()
            {
                for (var i = 0; i < 6; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            ComboBox? Find(string name) => window.GetLogicalDescendants().OfType<ComboBox>().SingleOrDefault(c => c.Name == name);
            KnobPopup? Popup(int knob) => session.SlotOf(Control.Knob(knob))?.Popup;

            session.Select(Control.Key(0));
            await Settle();
            Assert.Null(Find("KnobPopup")); // knobs only

            session.Select(Control.Knob(0));
            await Settle();
            Assert.Equal(0, Find("KnobPopup")!.SelectedIndex);
            Assert.False(session.Document.Dirty);
            Find("KnobPopup")!.SelectedIndex = 1;
            await Settle();
            Assert.Equal(new KnobPopup { Show = "toggl" }, Popup(0));
            Find("KnobPopupLook")!.SelectedIndex = 1;
            await Settle();
            Find("KnobPopupSeconds")!.SelectedIndex = 2;
            await Settle();
            Assert.Equal(new KnobPopup { Show = "toggl", Look = "dial", Seconds = 3 }, Popup(0));
            if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } output)
                window.CaptureRenderedFrame()!.Save(Path.Combine(output, "editor-knob-popup.png"));

            // It stays when the action changes, and works without one.
            session.SetAction(Control.Knob(0), "deck.brightness");
            Assert.Equal("dial", Popup(0)!.Look);
            session.SetAction(Control.Knob(0), null);
            await Settle();
            Assert.Equal("dial", Popup(0)!.Look);
            Assert.Equal("Toggl projects", MainWindow.Summary(session, Control.Knob(0)));
            Assert.False(session.CanMove(Control.Knob(0), Control.Key(3)));
            Assert.True(session.CanMove(Control.Knob(0), Control.Knob(1)));
            var saved = JsonSerializer.Deserialize<Slot>(JsonSerializer.Serialize(session.SlotOf(Control.Knob(0)), ProfileJson.Options), ProfileJson.Options)!;
            Assert.Equal(Popup(0), saved.Popup);
            Find("KnobPopup")!.SelectedIndex = 0;
            await Settle();
            Assert.Null(session.SlotOf(Control.Knob(0)));
            session.Undo();
            Assert.NotNull(Popup(0));

            // An empty knob offers it as well.
            session.Select(Control.Knob(2));
            await Settle();
            Find("KnobPopup")!.SelectedIndex = 2;
            await Settle();
            Assert.Equal("media", Popup(2)!.Show);
            Assert.Null(Find("KnobPopupLook"));
            window.Close();
            return true; // makes this Dispatch<T>, which waits for the async body
        }, CancellationToken.None);
    }

    [Fact]
    public async Task Editor_picks_and_orders_projects()
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, """{ "startPage": "main", "pages": { "main": { "knobs": [ { "action": "media.volume", "popup": { "show": "toggl", "items": [ { "id": "3", "name": "Infrastructure", "color": "#9e5bd9" } ] } } ] } } }""");
        await HeadlessApp.Session.Dispatch(async () =>
        {
            var fake = new FakeToggl
            {
                Answer = _ => JsonSerializer.Serialize(Enumerable.Range(0, 6).Select(i => new TogglProject(i + 1, 9, Names[i], Colors[i], true))),
            };
            var secrets = new MemorySecretStore();
            secrets.Set(TogglApi.SecretName, "x");
            var catalog = new ActionCatalogView(s => s.AddHttpClient<TogglApi>().ConfigurePrimaryHttpMessageHandler(() => fake), secrets);
            using var session = new EditorSession(new DeckPaths(path, Path.Combine(_dir, "data")), catalog,
                new Dockhand.Core.Remote.DeckClient("dockhand-test-" + Guid.NewGuid().ToString("N")));
            var window = new MainWindow(session) { Width = 1180, Height = 1080 };
            window.Show();
            async Task Settle()
            {
                for (var i = 0; i < 6; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            T Find<T>(string name) where T : Avalonia.Controls.Control => window.GetLogicalDescendants().OfType<T>().Single(c => c.Name == name);
            string[] Picked() => [.. (session.SlotOf(Control.Knob(0))!.Popup!.Items ?? []).Select(i => i.Name)];
            async Task Add(string name)
            {
                var add = Find<ComboBox>("KnobPopupAdd");
                add.SelectedItem = ((IEnumerable<SettingOption>)add.ItemsSource!).Single(o => o.Name == name);
                await Settle();
            }
            async Task Click(int row, int button)
            {
                var line = (Panel)Find<StackPanel>("KnobPopupItems").Children[row];
                line.Children.OfType<Button>().ElementAt(button).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await Settle();
            }

            session.Select(Control.Knob(0));
            await Settle();
            Assert.False(session.Document.Dirty);
            Assert.DoesNotContain((IEnumerable<SettingOption>)Find<ComboBox>("KnobPopupAdd").ItemsSource!, o => o.Name == "Infrastructure");
            await Add("Web Shop");
            await Add("Meetings");
            Assert.Equal(["Infrastructure", "Web Shop", "Meetings"], Picked());
            await Click(2, 0);
            Assert.Equal(["Infrastructure", "Meetings", "Web Shop"], Picked());
            await Click(0, 1);
            Assert.Equal(["Meetings", "Infrastructure", "Web Shop"], Picked());
            if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } output)
                window.CaptureRenderedFrame()!.Save(Path.Combine(output, "editor-knob-projects.png"));

            // Changing the look keeps the list.
            Find<ComboBox>("KnobPopupLook").SelectedIndex = 1;
            await Settle();
            Assert.Equal(["Meetings", "Infrastructure", "Web Shop"], Picked());
            await Click(0, 2);
            await Click(0, 2);
            await Click(0, 2);
            Assert.Null(session.SlotOf(Control.Knob(0))!.Popup!.Items); // empty = all
            session.Undo();
            await Settle();
            Assert.Equal(["Web Shop"], Picked());
            Assert.Single(Find<StackPanel>("KnobPopupItems").Children);
            Assert.Single(fake.Calls);
            window.Close();
            return true; // makes this Dispatch<T>, which waits for the async body
        }, CancellationToken.None);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
