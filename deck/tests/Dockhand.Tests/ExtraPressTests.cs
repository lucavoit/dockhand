using System.Text.Json;
using Dockhand.Actions;
using Dockhand.Actions.Info;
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

/// <summary>Double and long presses through the whole runtime.</summary>
public sealed class ExtraPressTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dockhand-press-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class FakeDisplay : IPopupDisplay
    {
        public bool IsAvailable => true;
        public volatile PopupPicture? Picture;
        public void Show(PopupPicture picture) => Picture = picture;
        public void Hide() => Picture = null;
    }

    public sealed class Log
    {
        private readonly List<string> _lines = [];
        public void Add(string line) { lock (_lines) _lines.Add(line); }
        public string[] All { get { lock (_lines) return [.. _lines]; } }
        public void Clear() { lock (_lines) _lines.Clear(); }
    }

    public sealed class SaySettings { public string? Label { get; set; } }

    public sealed class Say(Log log) : DeckAction<SaySettings>
    {
        public override Task OnKeyDownAsync() { log.Add(Settings.Label ?? "?"); return Task.CompletedTask; }
        public override Task OnTurnAsync(int ticks) { log.Add("turn"); return Task.CompletedTask; }
        public override void RenderPlaceholder(KeyCanvas canvas) => canvas.Clear(SKColors.Blue);
    }

    public sealed class TestMenu(Log log) : PopupMenu
    {
        private int _at;
        public override SKSize Size => new(200, 100);
        public override void Turn(int delta) => _at += delta;
        public override Func<Task>? Choose(bool pressed) => () => { log.Add("chose " + _at); return Task.CompletedTask; };
        public override void Draw(KeyCanvas canvas) { }
    }

    private static string A(string label) => $$"""{ "action": "test.say", "settings": { "label": "{{label}}" } }""";

    private static string Three(string name, string more = "") =>
        $$"""{ "action": "test.say", "settings": { "label": "{{name}}" }, "double": {{A(name + " double")}}, "long": {{A(name + " long")}} {{more}} }""";

    private async Task WithDeck(Func<DeckRuntime, FakeDisplay, Log, IServiceProvider, Task> test, ushort product = 0x3002)
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, $$"""
            { "startPage": "main",
              "menus": { "Pick": { "show": "test", "knob": 0, "seconds": 0 } },
              "pages": {
                "main": { "keys": [ {{A("plain")}}, {{Three("a")}}, {{Three("b", ", \"pressAtOnce\": true")}},
                                    { "action": "info.timer" }, { "action": "info.timer", "double": {{A("timer double")}} },
                                    { "double": { "menu": "Pick" }, "long": { "action": "deck.page", "settings": { "page": "other" } } } ],
                          "knobs": [ {{Three("knob")}} ] },
                "other": { "keys": [ null, null, null, null, null, { "action": "info.timer" } ] },
                "pad": { "pad": { "rows": 1, "columns": 1 }, "keys": [ { "chord": "F13", "action": "test.say", "settings": { "label": "pad" }, "double": {{A("pad double")}}, "long": {{A("pad long")}} } ] } } }
            """);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var display = new FakeDisplay();
        builder.Services.AddSingleton<IPopupDisplay>(display);
        builder.Services.AddSingleton<Log>();
        builder.Services.AddDeckRuntime(new DeckPaths(path, Path.Combine(_dir, "data")), new FakeDeviceSource(DeviceModels.Find(0x0300, product)!));
        builder.Services.AddDeckAction<Say>("test.say", "Say it");
        builder.Services.AddDeckAction<TimerAction>("info.timer");
        builder.Services.AddDeckAction<Dockhand.Actions.Deck.PageAction>("deck.page");
        builder.Services.AddPopupMenu<TestMenu>("test", "Test", "");
        using var host = builder.Build();
        await host.StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        await Wait.Until(() => runtime.Model is not null);
        await test(runtime, display, host.Services.GetRequiredService<Log>(), host.Services);
        await host.StopAsync();
    }

    private static void Down(DeckRuntime runtime, Control control) => runtime.Simulate(new InputEvent(control, InputKind.Down));
    private static void Up(DeckRuntime runtime, Control control) => runtime.Simulate(new InputEvent(control, InputKind.Up));

    private static void Tap(DeckRuntime runtime, Control control)
    {
        Down(runtime, control);
        Up(runtime, control);
    }

    private static async Task Expect(Log log, params string[] lines)
    {
        await Wait.Until(() => log.All.Length >= lines.Length, because: string.Join(", ", lines));
        await Task.Delay(400); // nothing more may follow
        Assert.Equal(lines, log.All);
        log.Clear();
    }

    [Fact]
    public Task Each_press_runs_its_own_action() => WithDeck(async (runtime, _, log, _) =>
    {
        foreach (var (control, name) in new[] { (Control.Key(1), "a"), (Control.Knob(0), "knob") })
        {
            Tap(runtime, control);
            Assert.Empty(log.All); // waits for a second press
            await Expect(log, name);
            Tap(runtime, control);
            Tap(runtime, control);
            await Expect(log, name + " double");
            Down(runtime, control);
            await Expect(log, name + " long"); // while still held
            Up(runtime, control);
            await Task.Delay(100);
            Assert.Empty(log.All);
        }
        // Without extras, nothing waits: the action runs on the touch, before the release.
        Down(runtime, Control.Key(0));
        await Expect(log, "plain");
        Up(runtime, Control.Key(0));
    });

    [Fact]
    public Task A_key_can_run_its_press_without_waiting() => WithDeck(async (runtime, _, log, _) =>
    {
        Tap(runtime, Control.Key(2));
        Tap(runtime, Control.Key(2));
        await Expect(log, "b", "b double");
    });

    [Fact]
    public Task Another_key_settles_a_press_that_still_waits() => WithDeck(async (runtime, _, log, _) =>
    {
        Tap(runtime, Control.Key(1));
        await Wait.Until(() => log.All.Length == 0);
        Tap(runtime, Control.Key(0));
        await Wait.Until(() => log.All.Length == 2, timeoutMs: 250, because: "both ran at once");
        Assert.Equal(["a", "plain"], log.All.Order());
    });

    [Fact]
    public Task A_pads_shortcut_has_a_double_press() => WithDeck(async (runtime, _, log, services) =>
    {
        var chord = services.GetRequiredService<ProfileStore>().Current.AllInputs().Single();
        runtime.Trigger(chord);
        await Expect(log, "pad");
        runtime.Trigger(chord);
        runtime.Trigger(chord);
        await Expect(log, "pad double");
    });

    [Fact]
    public Task A_menu_opens_on_a_double_press_and_its_knob_chooses_at_once() => WithDeck(async (runtime, display, log, services) =>
    {
        Tap(runtime, Control.Key(5));
        Tap(runtime, Control.Key(5));
        await Wait.Until(() => services.GetRequiredService<PopupMenus>().IsOpen);
        runtime.Simulate(new InputEvent(Control.Knob(0), InputKind.Turn, 2));
        Down(runtime, Control.Knob(0)); // has extras, but the menu comes first
        await Wait.Until(() => log.All.Length == 1, timeoutMs: 250);
        Up(runtime, Control.Knob(0));
        await Expect(log, "chose 2");
    });

    [Fact]
    public Task Letting_go_after_a_long_press_does_nothing_on_the_new_page() => WithDeck(async (runtime, _, _, _) =>
    {
        Down(runtime, Control.Key(5));
        await Wait.Until(() => runtime.CurrentPage == "other");
        await Wait.Until(() => runtime.Snapshot().Frames?.GetValueOrDefault(5) is not null);
        Up(runtime, Control.Key(5)); // a stopwatch sits here now, and a release starts it
        await Task.Delay(100);
        var frame = runtime.Snapshot().Frames![5];
        await Task.Delay(1200);
        Assert.Equal(frame, runtime.Snapshot().Frames![5]);
    });

    [Fact]
    public Task The_deck_shows_the_hold_and_what_ran() => WithDeck(async (runtime, display, _, _) =>
    {
        byte[]? Frame() => runtime.Snapshot().Frames?.GetValueOrDefault(1);
        await Wait.Until(() => Frame() is not null);
        var idle = Frame()!;
        using (var picture = SKBitmap.Decode(idle))
            Assert.NotEqual(picture.GetPixel(120, 120), picture.GetPixel(18, 18)); // the marks
        Down(runtime, Control.Key(1));
        await Wait.Until(() => !Frame()!.SequenceEqual(idle), because: "the frame fills");
        using (var picture = SKBitmap.Decode(Frame()!))
            Assert.Equal(new SKColor(0xF5, 0x9E, 0x0B), picture.GetPixel(80, 6));
        await Task.Delay(500);
        using (var picture = SKBitmap.Decode(Frame()!))
            Assert.NotEqual(SKColors.Blue, picture.GetPixel(72, 134)); // the long press' own face
        Up(runtime, Control.Key(1));
        await Wait.Until(() => Frame()!.SequenceEqual(idle), because: "back to normal");

        Tap(runtime, Control.Knob(0)); // no screen: a note on the PC
        Tap(runtime, Control.Knob(0));
        await Wait.Until(() => display.Picture is not null, because: "the note");
        await Wait.Until(() => display.Picture is null, because: "the note goes by itself");
    });

    [Fact]
    public Task A_deck_without_releases_has_no_long_press() => WithDeck(async (runtime, _, log, services) =>
    {
        var device = (FakeDeviceSource)services.GetRequiredService<IHidDeviceSource>();
        device.Stream!.Press(0x02);
        await Expect(log, "a");
        device.Stream!.Press(0x02);
        device.Stream!.Press(0x02);
        await Expect(log, "a double");
    }, product: 0x1003);

    [Fact]
    public Task The_timer_starts_at_once_and_resets_on_a_double_or_long_press() => WithDeck(async (runtime, _, log, _) =>
    {
        byte[]? Frame() => runtime.Snapshot().Frames?.GetValueOrDefault(3);
        await Wait.Until(() => Frame() is not null);
        var idle = Frame()!;
        async Task Starts() => await Wait.Until(() => !Frame()!.SequenceEqual(idle), because: "it runs");
        async Task Resets()
        {
            await Task.Delay(700);
            await Wait.Until(() => Frame()!.SequenceEqual(idle), because: "it is back at zero");
            await Task.Delay(1200);
            Assert.Equal(idle, Frame());
        }
        Down(runtime, Control.Key(3));
        await Starts();
        Up(runtime, Control.Key(3));
        Tap(runtime, Control.Key(3));
        await Resets();

        Down(runtime, Control.Key(3));
        await Resets(); // while held
        Up(runtime, Control.Key(3));

        // A double press of your own replaces the reset; holding still resets.
        Tap(runtime, Control.Key(4));
        Tap(runtime, Control.Key(4));
        await Expect(log, "timer double");
    });

    [Fact]
    public void The_profile_stays_short_and_reads_back()
    {
        var plain = JsonSerializer.Serialize(new Slot { Action = "x" }, ProfileJson.Options);
        foreach (var name in new[] { "double", "long", "pressAtOnce", "marks", "extras" })
            Assert.DoesNotContain($"\"{name}\"", plain);
        Assert.DoesNotContain("\"presses\"", JsonSerializer.Serialize(new Profile(), ProfileJson.Options));

        var slot = new Slot { Action = "x", Double = new ExtraPress { Action = "y", Label = "Why" }, Long = new ExtraPress { Menu = "Songs" }, PressAtOnce = true, Marks = false };
        var back = JsonSerializer.Deserialize<Slot>(JsonSerializer.Serialize(slot, ProfileJson.Options), ProfileJson.Options)!;
        Assert.Equal(slot.Fingerprint, back.Fingerprint);
        Assert.NotEqual(slot.Fingerprint, new Slot { Action = "x" }.Fingerprint);
        Assert.Equal((500, 350), (new PressSettings { DoubleMs = 9000 }.DoubleWindow, new PressSettings { LongMs = 1 }.LongHold));
    }

    [Fact]
    public void Exports_leave_programs_of_extra_presses_out()
    {
        var script = Path.Combine(_dir, "run.ps1");
        File.WriteAllText(script, "echo");
        var profile = new Profile { Pages = { ["main"] = new Page { Keys = [new Slot { Action = "x", Long = new ExtraPress { Action = "system.script", Settings = JsonSerializer.SerializeToElement(new { file = script }) } }] } } };
        Assert.Equal(0, ProfileArchive.Export(JsonSerializer.Serialize(profile, ProfileJson.Options), Path.Combine(_dir, "a.dockhand")));
    }

    [Fact]
    public void Drawings_for_a_look()
    {
        if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is not { Length: > 0 } dir)
            return;
        void Save(string name, Action<KeyCanvas> draw) => File.WriteAllBytes(Path.Combine(dir, name + ".png"), KeyRenderer.RenderPreviewPng(draw, 288));
        void Key(KeyCanvas c) { c.Surface(Theme.Accent); c.IconAndLabel((x, y, s) => c.Icon("mic", x, y, s, Theme.Accent), "Mute", Theme.Text); }
        Save("marks", c => { Key(c); PressMarks.Draw(c, true, true); });
        Save("double", c => { Key(c); PressMarks.Draw(c, true, false); });
        Save("long", c => { Key(c); PressMarks.Draw(c, false, true); });
        Save("hold", c => { Key(c); PressMarks.Draw(c, true, true); PressMarks.DrawHold(c, 0.6f); });
        Save("ran", c => PressMarks.DrawRan(c, new ActionFace("Raise hand", KeyCanvas.Color("#a78bfa"), (k, x, y, s) => k.Icon("hand", x, y, s, KeyCanvas.Color("#a78bfa")))));
    }
}
