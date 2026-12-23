#pragma warning disable CS0618 // Bitmap.Save(string): the simple overload is enough for test screenshots
using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Threading;
using Dockhand.Actions;
using Dockhand.Actions.AiUsage;
using Dockhand.Core;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Device;
using Dockhand.Editor;
using Dockhand.Host;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dockhand.Tests;

/// <summary>
/// The running deck and the editor talking over the real control pipe. Also writes the
/// editor screenshots for the README when DOCKHAND_SCREENSHOTS names a folder.
/// </summary>
[Collection("pipe")] // one pipe name per machine
public sealed class LiveEditorTests : IAsyncDisposable
{
    private static readonly DeviceModel Model = DeviceModels.Find(0x0300, 0x3002)!;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "deck-live-" + Guid.NewGuid().ToString("N"));
    private IHost? _host;

    private async Task<(IHost Host, DeckPaths Paths)> StartDeckAsync()
    {
        Directory.CreateDirectory(_root);
        var example = Path.Combine(AppContext.BaseDirectory, "profile.example.json");
        var profile = Path.Combine(_root, "profile.json");
        // The example profile, with Claude in place of Copilot (no Copilot sign-in on CI).
        File.WriteAllText(profile, File.ReadAllText(example).Replace("\"provider\": \"copilot\", \"style\": \"bar\"", "\"provider\": \"claude\", \"claudeMetric\": \"week\", \"style\": \"bar\", \"theme\": \"blue\""));
        WriteClaudeTranscript(Path.Combine(_root, "claude"));

        var paths = new DeckPaths(profile, Path.Combine(_root, "data"));
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(paths, new FakeDeviceSource(Model));
        builder.Services.AddBuiltInActions();
        builder.Services.AddSingleton(new ClaudeUsageReader([Path.Combine(_root, "claude")]));
        builder.Services.AddHostedService<ControlPipe>();
        _host = builder.Build();
        await _host.StartAsync();
        return (_host, paths);
    }

    private static void WriteClaudeTranscript(string root)
    {
        var dir = Path.Combine(root, "projects", "demo");
        Directory.CreateDirectory(dir);
        var now = DateTimeOffset.UtcNow;
        var block = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(-2);
        var lines = new List<string>();
        void Add(DateTimeOffset at, int tokens, string id) => lines.Add(JsonSerializer.Serialize(new
        {
            timestamp = at.ToString("O"),
            requestId = "r" + id,
            message = new { id, usage = new { input_tokens = tokens, output_tokens = tokens / 4, cache_creation_input_tokens = 0, cache_read_input_tokens = 0 } },
        }));
        for (var i = 0; i < 26; i++) Add(block.AddDays(-2).AddMinutes(i * 9), 20_000, "old" + i);   // the previous peak block
        for (var i = 0; i < 16; i++) Add(block.AddMinutes(i * 7), 20_000, "now" + i);              // the current block
        File.WriteAllLines(Path.Combine(dir, "t.jsonl"), lines);
    }

    [Fact]
    public async Task Editor_gets_live_frames_and_presses_reach_the_deck()
    {
        var (host, paths) = await StartDeckAsync();
        using var client = new DeckClient();
        DeckReply? reply = null;
        await Wait.Until(() =>
        {
            reply = client.SendAsync(new DeckRequest("snapshot"), 1000).GetAwaiter().GetResult();
            return reply?.Snapshot?.Frames?.GetValueOrDefault(4) is not null; // the clock key
        }, 8000, "live frames over the pipe");
        Assert.Equal(Model.ToString(), reply!.Snapshot!.Device);
        Assert.Equal("main", reply.Snapshot.Page);

        // The "apps" page key on the deck switches the page.
        var press = await client.SendAsync(new DeckRequest("input", Control: "key", Index: 5, Kind: "press"));
        Assert.True(press!.Ok);
        await Wait.Until(() => client.SendAsync(new DeckRequest("snapshot")).GetAwaiter().GetResult()?.Snapshot?.Page == "apps", because: "page key pressed");

        var bad = await client.SendAsync(new DeckRequest("input", Control: "pedal"));
        Assert.False(bad!.Ok);
        Assert.Contains("pedal", bad.Error);
    }

    [Fact]
    public async Task The_wizard_finds_the_dock_and_lights_it_up()
    {
        var (_, paths) = await StartDeckAsync();
        await HeadlessApp.Session.Dispatch(async () =>
        {
            using var session = new EditorSession(paths);
            Directory.CreateDirectory(paths.DataDirectory);
            File.WriteAllText(paths.FirstRunPath, "");
            var window = new MainWindow(session) { Width = 980, Height = 620 };
            window.Show();
            T Find<T>(string name) where T : Avalonia.Controls.Control => Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<T>().Single(c => c.Name == name);
            void Click(string name) => Find<Avalonia.Controls.Button>(name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            async Task Settle(Func<bool> until)
            {
                for (var i = 0; i < 100 && !until(); i++)
                {
                    await session.PollAsync();
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(30);
                }
                Assert.True(until());
            }
            Click("WizardNext"); // it may ask before the running deck has answered; then the page changes by itself
            await Settle(() => session.Device is not null && Find<Avalonia.Controls.Button>("WizardNext").Content is "Next");
            Click("WizardTest");
            await Settle(() => Find<Avalonia.Controls.TextBlock>("WizardMessage").Text?.StartsWith("Every key", StringComparison.Ordinal) == true);
            if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } output)
            {
                await Task.Delay(300);
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                window.CaptureRenderedFrame()!.Save(Path.Combine(output, "wizard-2-dock.png"));
            }
            Click("WizardSkip");
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } folder)
                window.CaptureRenderedFrame()!.Save(Path.Combine(folder, "editor-narrow.png"));
            window.Close();
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task A_poll_that_ends_after_the_editor_closed_says_nothing()
    {
        // A deck of its own, which leaves the second question open: a real one may answer before the editor closes.
        var name = "dockhand-test-" + Guid.NewGuid().ToString("N");
        await using var server = DeckPipe.CreateServer(name);
        var connected = server.WaitForConnectionAsync();
        using var session = new EditorSession(new DeckPaths(Path.Combine(_root, "profile.json"), Path.Combine(_root, "data")), client: new DeckClient(name));
        var first = session.PollAsync();
        await connected.WaitAsync(TimeSpan.FromSeconds(5));
        using var questions = new StreamReader(server, leaveOpen: true);
        await using var answers = new StreamWriter(server, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        await questions.ReadLineAsync();
        await answers.WriteLineAsync(JsonSerializer.Serialize(new DeckReply(true, Snapshot: new(1, "main", ["main"], "Deck", 50, false, 6, 3, 3, null)), DeckProtocol.Json));
        await first;
        Assert.True(session.Live);

        var changes = 0;
        session.Changed += () => changes++;
        var poll = session.PollAsync();
        await questions.ReadLineAsync();
        Assert.False(poll.IsCompleted);
        session.Dispose();
        changes = 0; // a quick answer may have come before the editor closed; only what follows counts
        await poll.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task Closing_the_client_while_a_request_is_being_written_is_fine()
    {
        var name = "dockhand-test-" + Guid.NewGuid().ToString("N");
        await using var server = DeckPipe.CreateServer(name);
        var connected = server.WaitForConnectionAsync();
        var client = new DeckClient(name);
        // More than the pipe holds, and nobody reads it: the write can't finish.
        var request = client.SendAsync(new DeckRequest("page", Name: new string('x', 8_000_000)), 5000);
        await connected;
        await Task.Delay(200);
        Assert.False(request.IsCompleted);
        client.Dispose();
        Assert.Null(await request.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Page_buttons_cycle_and_go_home()
    {
        var (host, _) = await StartDeckAsync();
        var runtime = host.Services.GetRequiredService<Dockhand.Core.Runtime.DeckRuntime>();
        Task Go(string page) => runtime.PressAsync("deck.page", JsonSerializer.SerializeToElement(new { page }));
        Assert.Equal("main", runtime.HomePage);
        await Go("next");
        Assert.Equal("apps", runtime.CurrentPage);
        await Go("home");
        Assert.Equal("main", runtime.CurrentPage);
        await Go("previous");
        Assert.Equal("apps", runtime.CurrentPage); // wraps around
        await Go("next");
        Assert.Equal("main", runtime.CurrentPage);
    }

    [Fact]
    public async Task Screenshots()
    {
        var output = Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS");
        if (string.IsNullOrEmpty(output))
            return;
        Directory.CreateDirectory(output);

        var (host, paths) = await StartDeckAsync();
        await Task.Delay(1500); // let the usage service read the transcript
        await HeadlessApp.Session.Dispatch(async () =>
        {
            using var session = new EditorSession(paths);
            var window = new MainWindow(session) { Width = 1180, Height = 860 };
            window.Show();

            async Task Settle()
            {
                for (var i = 0; i < 12; i++)
                {
                    await session.PollAsync();
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(120);
                }
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            void Save(string name)
            {
                var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No frame rendered");
                frame.Save(Path.Combine(output, name));
            }

            session.Select(Control.Key(0));
            await Settle();
            Save("editor-main.png");

            session.Select(Control.Knob(0));
            await Settle();
            Save("editor-knob.png");

            session.Select(Control.Key(3));
            var hotkey = new SettingsEditor(session.Catalog.Fields("system.hotkey"), session.SlotOf(Control.Key(3))!.Settings);
            hotkey.SetText(session.Catalog.Fields("system.hotkey").First(f => f.Key == "icon"), "mic-off");
            session.SetSettings(Control.Key(3), hotkey.ToElement());
            session.EditDeckStyle();
            session.Select(Control.Key(3));
            await Settle();
            await Settle();
            Save("editor-hotkey.png");

            session.SelectPage("apps");
            session.Select(Control.Key(0));
            await Settle();
            Save("editor-apps.png");

            session.SelectPage("main");
            session.SetDeckStyle(System.Text.Json.JsonSerializer.SerializeToElement(new { preset = "cartoon" }));
            session.EditDeckStyle();
            await Settle();
            await Settle();
            Save("editor-deck-style.png");

            // Trying the keys: a click presses on the running deck, and leaving the panel ends it.
            session.TryKeys = true;
            await Settle();
            Assert.True(window.TestMode);
            session.CloseDeckStyle();
            Assert.False(window.TestMode);

            // Select first: the open form must not undo an edit made elsewhere.
            session.Select(Control.Key(5));
            await Settle();
            session.SetStyle(Control.Key(5), System.Text.Json.JsonSerializer.SerializeToElement(new { preset = "glass", textSize = 110 }));
            await Settle();
            await Settle();
            Assert.Equal("glass", session.SlotOf(Control.Key(5))!.Style?.Preset);
            session.EditDeckStyle();
            session.Select(Control.Key(5)); // rebuild the form with the new values
            window.Height = 1120; // show the Appearance section
            await Settle();
            Save("editor-key-style.png");
            window.Close();

            var settings = new SettingsWindow(session);
            settings.Show();
            settings.Show(SettingsTab.Backup);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            settings.CaptureRenderedFrame()?.Save(Path.Combine(output, "settings.png"));
            settings.Close();

            return true;
        }, CancellationToken.None);

        await _host!.StopAsync();
        _host.Dispose();
        _host = null;
        await HeadlessApp.Session.Dispatch(async () =>
        {
            using var session = new EditorSession(paths);
            var window = new MainWindow(session) { Width = 1180, Height = 860 };
            window.Show();
            await session.PollAsync();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Save(Path.Combine(output, "editor-offline.png"));
            window.Close();
            return true;
        }, CancellationToken.None);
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
}
