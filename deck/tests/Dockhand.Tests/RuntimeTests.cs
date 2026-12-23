using Dockhand.Core;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using Dockhand.Core.Runtime;
using Dockhand.Core.Services;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Dockhand.Tests;

/// <summary>End to end: host + runtime + fake USB device.</summary>
public sealed class RuntimeTests : IAsyncDisposable
{
    private static readonly DeviceModel Model = DeviceModels.Find(0x0300, 0x1003)!; // v2: no key-up

    private readonly string _root = Path.Combine(Path.GetTempPath(), "deck-rt-" + Guid.NewGuid().ToString("N"));
    private readonly FakeDeviceSource _device = new(Model);
    private IHost? _host;

    public sealed class GateService : DeckService
    {
        private readonly TaskCompletionSource _open = new();
        public void Open() => _open.TrySetResult();
        protected override async Task StartAsync(CancellationToken ct)
        {
            await _open.Task.WaitAsync(ct);
            Ready();
        }
    }

    public sealed class CounterAction(GateService gate) : DeckAction
    {
        public static int Downs, Ups;
        public GateService Gate { get; } = gate;
        public override Task OnKeyDownAsync() { Interlocked.Increment(ref Downs); return Task.CompletedTask; }
        public override Task OnKeyUpAsync() { Interlocked.Increment(ref Ups); return Task.CompletedTask; }
        public override void RenderPlaceholder(KeyCanvas c) => c.Clear(SKColors.Blue);
        public override void Render(KeyCanvas c) => c.Clear(SKColors.Red);
    }

    private const string ProfileJson = """
        // comments are allowed
        {
          "brightness": 33,
          "pages": {
            "main": { "keys": [ { "action": "test.counter" }, null, { "action": "does.not.exist" } ] },
            "second": { "keys": [ null, { "action": "test.counter" } ] }
          }
        }
        """;

    private async Task<IHost> StartAsync()
    {
        Directory.CreateDirectory(_root);
        var profilePath = Path.Combine(_root, "profile.json");
        if (!File.Exists(profilePath))
            File.WriteAllText(profilePath, ProfileJson);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(profilePath, Path.Combine(_root, "data")), _device);
        builder.Services.AddDeckService<GateService>();
        builder.Services.AddDeckAction<CounterAction>("test.counter");
        _host = builder.Build();
        await _host.StartAsync();
        return _host;
    }

    private static bool IsColor(byte[] jpeg, SKColor expected)
    {
        using var bitmap = SKBitmap.Decode(jpeg);
        var c = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
        return Math.Abs(c.Red - expected.Red) < 30 && Math.Abs(c.Green - expected.Green) < 30 && Math.Abs(c.Blue - expected.Blue) < 30;
    }

    private byte[]? LastFrame(int key) =>
        _device.Stream?.Frames(Model.PacketSize).LastOrDefault(f => f.Key == key).Jpeg;

    [Fact]
    public async Task Cached_frames_go_out_first_then_placeholder_then_live_render()
    {
        // A frame from "last time" in the cache.
        var cache = new FrameCache(Path.Combine(_root, "data", "frames"));
        var cached = KeyRenderer.Render(Model, c => c.Clear(SKColors.Lime));
        cache.Save(Model, "main", 0, cached);

        var host = await StartAsync();
        var stream = _device.Stream!;

        // 1. the very first image on key 1 is the cached one
        await Wait.Until(() => stream.Frames(Model.PacketSize).Any());
        Assert.Equal(cached, stream.Frames(Model.PacketSize)[0].Jpeg);
        Assert.Equal(33, stream.Writes[1][11]); // brightness from the profile, right after DIS

        // 2. service not ready yet: the cached frame stays, a placeholder (blue) does not replace it
        await Task.Delay(300);
        Assert.Equal(cached, LastFrame(0));

        // 3. service ready: live render (red), and it is cached for next time
        host.Services.GetRequiredService<GateService>().Open();
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "live frame");
        await Wait.Until(() => cache.Load(Model, "main").TryGetValue(0, out var c) && IsColor(c, SKColors.Red), because: "cached live frame");

        // unknown actions show an error frame instead of crashing; empty keys are black
        await Wait.Until(() => LastFrame(2) is not null && LastFrame(1) is { } f && IsColor(f, SKColors.Black));
    }

    [Fact]
    public async Task Grouped_keys_share_one_picture_and_keep_their_own_press()
    {
        CounterAction.Downs = CounterAction.Ups = 0;
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "profile.json"), """
            { "pages": { "main": {
                "groups": [ { "column": 0, "row": 0, "columns": 2, "rows": 1, "show": "text", "text": "Hello world" } ],
                "keys": [ { "action": "test.counter" } ] } } }
            """);
        var host = await StartAsync();
        host.Services.GetRequiredService<GateService>().Open();

        // key 0 has an action, key 1 has none: both show their part of the group, not the action's red or the empty black
        await Wait.Until(() => LastFrame(0) is not null && LastFrame(1) is not null && LastFrame(2) is { } black && IsColor(black, SKColors.Black));
        Assert.False(IsColor(LastFrame(0)!, SKColors.Red));
        Assert.False(IsColor(LastFrame(1)!, SKColors.Black));
        Assert.NotEqual(LastFrame(0), LastFrame(1));

        _device.Stream!.Press(0x01);
        await Wait.Until(() => CounterAction.Downs == 1, because: "the grouped key still does its action");
    }

    [Fact]
    public async Task Unchanged_frames_are_not_resent()
    {
        var host = await StartAsync();
        host.Services.GetRequiredService<GateService>().Open();
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red));
        var before = _device.Stream!.Frames(Model.PacketSize).Count(f => f.Key == 0);
        host.Services.GetRequiredService<DeckRuntime>().RedrawAll();
        await Task.Delay(300);
        Assert.Equal(before, _device.Stream!.Frames(Model.PacketSize).Count(f => f.Key == 0));
    }

    [Fact]
    public async Task Press_waits_for_service_and_synthesises_key_up_on_v2()
    {
        CounterAction.Downs = CounterAction.Ups = 0;
        var host = await StartAsync();
        await Wait.Until(() => _device.Stream is not null);
        _device.Stream!.Press(0x01);
        await Task.Delay(200);
        Assert.Equal(0, CounterAction.Downs); // held until the service is ready
        host.Services.GetRequiredService<GateService>().Open();
        await Wait.Until(() => CounterAction.Downs == 1 && CounterAction.Ups == 1);
    }

    [Fact]
    public async Task Page_switch_and_profile_reload()
    {
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        runtime.GoToPage("second");
        Assert.Equal("second", runtime.CurrentPage);
        runtime.Back();
        Assert.Equal("main", runtime.CurrentPage);

        File.WriteAllText(Path.Combine(_root, "profile.json"), ProfileJson.Replace("\"brightness\": 33", "\"brightness\": 80"));
        await Wait.Until(() => runtime.Brightness == 80, because: "profile reload");
        await Wait.Until(() => _device.Stream!.Writes.Any(w => w[6] == (byte)'L' && w[11] == 80));
    }

    [Fact]
    public async Task Reconnects_after_unplug()
    {
        await StartAsync();
        var first = _device.Stream!;
        first.Unplug();
        await Wait.Until(() => _device.Stream != first && _device.Stream!.CountCommand("DIS") >= 1, because: "reconnect");
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Virtual_deck_renders_and_takes_input_without_a_device()
    {
        _device.Plugged = false;
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        var gate = host.Services.GetRequiredService<GateService>();

        var first = runtime.Snapshot();
        Assert.Null(first.Device);
        Assert.Equal(6, first.Keys);

        // Placeholder (blue) until the service is ready, then live (red); empty keys are null.
        await Wait.Until(() => runtime.Snapshot().Frames?.GetValueOrDefault(0) is { } png && IsColor(png, SKColors.Blue), because: "placeholder preview");
        Assert.True(runtime.Snapshot().Frames!.ContainsKey(1));
        Assert.Null(runtime.Snapshot().Frames![1]);
        gate.Open();
        await Wait.Until(() => runtime.Snapshot().Frames?.GetValueOrDefault(0) is { } png && IsColor(png, SKColors.Red), because: "live preview");

        var downs = CounterAction.Downs;
        runtime.Simulate(new InputEvent(Control.Key(0), InputKind.Down));
        await Wait.Until(() => CounterAction.Downs > downs, because: "simulated press reaches the action");

        // Unchanged state: no frames resent.
        var snap = runtime.Snapshot();
        await Task.Delay(100);
        Assert.Null(runtime.Snapshot(snap.Version).Frames);

        runtime.GoToPage("second");
        var after = runtime.Snapshot(snap.Version);
        Assert.Equal("second", after.Page);
        Assert.NotNull(after.Frames);
    }

    [Fact]
    public async Task An_extra_pad_input_presses_the_deck_key()
    {
        _device.Plugged = false;
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        host.Services.GetRequiredService<GateService>().Open();
        await Wait.Until(() => runtime.Snapshot().Frames?.GetValueOrDefault(0) is not null, because: "key 0 shows");

        var downs = CounterAction.Downs;
        runtime.Trigger(new InputBinding { Chord = "F13", Control = "key", Index = 0 });
        await Wait.Until(() => CounterAction.Downs > downs, because: "the pad's shortcut presses the deck key");
    }

    [Fact]
    public async Task A_pad_key_runs_its_own_action_without_touching_the_deck()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "profile.json"), """
            { "pages": { "main": { "keys": [ null ] } },
              "pads": { "Keychron": { "keys": [ { "chord": "F13", "action": "test.counter" }, null, { "chord": "Ctrl+Alt+Shift+F2", "turnRight": "F14", "action": "test.counter" } ] } } }
            """);
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        host.Services.GetRequiredService<GateService>().Open();
        var profile = host.Services.GetRequiredService<ProfileStore>().Current;
        var inputs = profile.AllInputs().ToList();
        Assert.Equal(["F13", "Ctrl+Alt+Shift+F2", "F14"], inputs.Select(i => i.Chord));
        Assert.All(inputs, i => Assert.True(i.IsValid, i.Chord));
        Assert.Equal([InputBinding.PadBase, InputBinding.PadBase + 2, InputBinding.PadBase + 2], inputs.Select(i => i.Index));

        await Wait.Until(() => runtime.Describe().Contains("test.counter") && !runtime.Describe().Contains("waiting for services"), because: "pad keys exist");
        var downs = CounterAction.Downs;
        runtime.Trigger(inputs[0]);
        await Wait.Until(() => CounterAction.Downs > downs, because: "the pad's shortcut runs the pad key's action");
        await Task.Delay(200);
        Assert.DoesNotContain(_device.Stream!.Frames(Model.PacketSize), f => f.Key >= 6); // nothing was drawn for the pad on the deck
    }

    [Fact]
    public async Task Style_changes_in_the_profile_redraw_keys()
    {
        var host = await StartAsync();
        var gate = host.Services.GetRequiredService<GateService>();
        gate.Open();
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "live render");

        var path = Path.Combine(_root, "profile.json");
        File.WriteAllText(path, ProfileJson.Replace("\"brightness\": 33,", "\"brightness\": 33, \"style\": { \"background\": \"#ffff00\" },"));
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Yellow), because: "deck-wide background");

        File.WriteAllText(path, ProfileJson
            .Replace("\"brightness\": 33,", "\"brightness\": 33, \"style\": { \"background\": \"#ffff00\" },")
            .Replace("{ \"action\": \"test.counter\" }, null", "{ \"action\": \"test.counter\", \"style\": { \"background\": \"#00ff00\" } }, null"));
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Lime), because: "key's own background wins");
    }

    [Fact]
    public async Task Screensaver_covers_keys_and_the_next_press_only_ends_it()
    {
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        host.Services.GetRequiredService<GateService>().Open();
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "live render");

        runtime.StartScreensaver();
        Assert.True(runtime.IsScreensaverOn);
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Black), because: "screensaver frame");

        var downs = CounterAction.Downs;
        runtime.Simulate(new InputEvent(Control.Key(0), InputKind.Down));
        Assert.False(runtime.IsScreensaverOn);
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "keys drawn again");
        await Task.Delay(50);
        Assert.Equal(downs, CounterAction.Downs);
    }

    [Fact]
    public async Task Light_test_covers_every_key_and_then_the_page_comes_back()
    {
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        host.Services.GetRequiredService<GateService>().Open();
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "live render");
        var page = LastFrame(0)!;

        Assert.True(runtime.LightTest(TimeSpan.FromMilliseconds(400)));
        await Wait.Until(() => Enumerable.Range(0, 6).All(k => LastFrame(k) is not null) && !LastFrame(0)!.SequenceEqual(page), because: "numbers on all keys");
        var numbers = LastFrame(0)!;
        runtime.RedrawAll(); // what an action draws meanwhile must not show
        await Task.Delay(100);
        Assert.Equal(numbers, LastFrame(0));
        await Wait.Until(() => LastFrame(0)!.SequenceEqual(page), because: "the page is back");
    }

    [Fact]
    public async Task Screensaver_stays_while_the_editor_changes_it()
    {
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        host.Services.GetRequiredService<GateService>().Open();
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "live render");
        runtime.StartScreensaver();
        Assert.True(runtime.Snapshot().Screensaver);
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Black), because: "screensaver frame");

        // An action in "keys" is not something a screensaver key can show.
        File.WriteAllText(Path.Combine(_root, "profile.json"),
            ProfileJson.Replace("\"brightness\": 33,", "\"brightness\": 33, \"screen\": { \"screensaverBackground\": \"#0000ff\", \"keys\": [ { \"action\": \"test.counter\", \"show\": \"test.counter\" } ] },"));
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Blue), because: "new background");
        Assert.True(runtime.IsScreensaverOn);
        runtime.StopScreensaver();
        Assert.False(runtime.Snapshot().Screensaver);
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "keys are back");
    }

    [Fact]
    public async Task Locked_pc_shows_the_screensaver_until_unlock()
    {
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        host.Services.GetRequiredService<GateService>().Open();
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "live render");

        runtime.SetLocked(true);
        Assert.True(runtime.IsScreensaverOn);
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Black), because: "screensaver frame");

        // Presses do nothing while locked, not even end the screensaver.
        var downs = CounterAction.Downs;
        runtime.Simulate(new InputEvent(Control.Key(0), InputKind.Down));
        await Task.Delay(50);
        Assert.True(runtime.IsScreensaverOn);
        Assert.Equal(downs, CounterAction.Downs);

        runtime.SetLocked(false);
        Assert.False(runtime.IsScreensaverOn);
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "keys are back");
        runtime.Simulate(new InputEvent(Control.Key(0), InputKind.Down));
        await Wait.Until(() => CounterAction.Downs > downs, because: "keys work again");
    }

    [Fact]
    public async Task Unlock_wakes_a_deck_that_fell_asleep_while_locked_only()
    {
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();

        runtime.SetLocked(true);
        runtime.Sleep();
        runtime.Simulate(new InputEvent(Control.Key(0), InputKind.Down));
        Assert.False(runtime.IsAsleep);
        Assert.True(runtime.IsScreensaverOn, "a press while locked lights the screensaver, not the keys");
        runtime.Sleep();
        runtime.SetLocked(false);
        Assert.False(runtime.IsAsleep);
        Assert.False(runtime.IsScreensaverOn);

        runtime.Sleep(); // turned off by hand, then locked
        runtime.SetLocked(true);
        runtime.SetLocked(false);
        Assert.True(runtime.IsAsleep);
    }

    /// <summary>Standby locks the PC and leaves a connection that takes presses but shows no pictures.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Keys_come_back_after_standby(bool unlockFirst)
    {
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        runtime.ResumeDelay = TimeSpan.FromMilliseconds(100);
        host.Services.GetRequiredService<GateService>().Open();
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "live render");
        runtime.SetLocked(true);
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Black), because: "screensaver frame");
        var old = _device.Stream!;
        old.HalfDead = true;

        if (unlockFirst)
            runtime.SetLocked(false);
        runtime.OnPcResumed();
        runtime.OnPcResumed(); // Windows sends several signals; one reconnect is enough
        await Wait.Until(() => !ReferenceEquals(_device.Stream, old), because: "opened afresh");
        var fresh = _device.Stream!;
        if (!unlockFirst)
        {
            await Wait.Until(() => LastFrame(0) is not null, because: "screensaver again");
            Assert.True(runtime.IsScreensaverOn);
            Assert.All(fresh.Frames(Model.PacketSize), f => Assert.False(f.Key == 0 && IsColor(f.Jpeg, SKColors.Red), "no key shows while locked"));
            runtime.SetLocked(false);
        }
        await Wait.Until(() => LastFrame(0) is { } f && IsColor(f, SKColors.Red), because: "keys are back");
        var downs = CounterAction.Downs;
        fresh.Press(0x01);
        await Wait.Until(() => CounterAction.Downs > downs, because: "keys work");
        await Task.Delay(200);
        Assert.Same(fresh, _device.Stream);
    }

    [Fact]
    public async Task A_screen_turned_off_stays_off_when_the_pc_wakes()
    {
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        var old = _device.Stream!;
        runtime.Sleep();
        runtime.ReconnectDeck();
        Assert.NotSame(old, _device.Stream);
        Assert.True(runtime.IsAsleep);
        await Wait.Until(() => _device.Stream!.Writes.Any(w => w.AsSpan(6, 3).SequenceEqual("HAN"u8)), because: "screen off again");
        _device.Stream!.Press(0x01);
        await Wait.Until(() => !runtime.IsAsleep, because: "a press wakes it");
    }

    [Fact]
    public async Task A_deck_that_fails_on_the_first_write_is_opened_again()
    {
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        _device.FailNext = true;
        runtime.ReconnectDeck();
        var failed = _device.Stream;
        await Wait.Until(() => !ReferenceEquals(_device.Stream, failed) && LastFrame(1) is not null, because: "retried");
    }

    [Fact]
    public async Task Screensaver_while_locked_can_be_turned_off()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "profile.json"),
            ProfileJson.Replace("\"brightness\": 33,", "\"brightness\": 33, \"screen\": { \"screensaverWhenLocked\": false },"));
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        runtime.SetLocked(true);
        Assert.False(runtime.IsScreensaverOn);
    }

    [Fact]
    public async Task Pages_follow_the_program_in_front()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "profile.json"), """
            { "pages": { "main": {}, "music": {}, "code": { "apps": ["Code.exe"] }, "web": { "apps": ["chrome", "firefox"] } } }
            """);
        var runtime = (await StartAsync()).Services.GetRequiredService<DeckRuntime>();
        string After(string? app)
        {
            runtime.SetFrontApp(app);
            return runtime.CurrentPage;
        }

        Assert.Equal("main", After("explorer"));
        Assert.Equal("code", After("code"));
        Assert.Equal("web", After("Firefox"));
        Assert.Equal("web", After(null));          // nothing known: stay
        Assert.Equal("main", After("notepad"));    // back to where it was before the first switch

        // A page picked by hand stays while the same program is in front, and after leaving it.
        Assert.Equal("code", After("Code"));
        runtime.GoToPage("music");
        Assert.Equal("music", After("Code"));
        Assert.Equal("music", After("notepad"));
        Assert.Equal("web", After("chrome"));
        Assert.Equal("music", After("notepad"));

        // Going there by hand is not an automatic switch, so leaving the program changes nothing.
        runtime.GoToPage("code");
        Assert.Equal("code", After("Code"));
        Assert.Equal("code", After("notepad"));

        // Nothing moves while Windows is locked.
        runtime.SetLocked(true);
        Assert.Equal("code", After("chrome"));
        runtime.SetLocked(false);
        Assert.Equal("web", After("chrome"));
    }

    /// <summary>Windows only: the real tray window signs up for lock messages and passes them on.</summary>
    [Fact]
    public async Task Tray_window_reports_lock_and_unlock()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var host = await StartAsync();
        var runtime = host.Services.GetRequiredService<DeckRuntime>();
        var tray = ActivatorUtilities.CreateInstance<Dockhand.Host.Tray.TrayIcon>(host.Services,
            ActivatorUtilities.CreateInstance<Dockhand.Core.Remote.RemoteServer>(host.Services));
        await tray.StartAsync(CancellationToken.None);
        try
        {
            Assert.NotEqual(IntPtr.Zero, tray.Window);
            Assert.True(tray.WatchesLock);
            Assert.True(tray.WatchesFront);
            _ = Dockhand.Host.Tray.FrontWindow.Program(Environment.ProcessId); // whatever is in front, it must not throw
            PostMessageW(tray.Window, 0x02B1, 7, 0);
            await Wait.Until(() => runtime.IsScreensaverOn, because: "locked");
            PostMessageW(tray.Window, 0x02B1, 8, 0);
            await Wait.Until(() => !runtime.IsScreensaverOn, because: "unlocked");

            Assert.True(tray.WatchesDisplay);
            var before = _device.Stream;
            PostMessageW(tray.Window, 0x0218, 0x12, 0); // the PC woke up
            await Wait.Until(() => !ReferenceEquals(_device.Stream, before), because: "deck opened afresh");
        }
        finally
        {
            await tray.StopAsync(CancellationToken.None);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}
