using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Dockhand.Core;
using Dockhand.Core.Configuration;
using Dockhand.Core.Connect;
using Dockhand.Core.Remote;
using Dockhand.Device;
using Dockhand.Editor;
using Dockhand.Host;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dockhand.Tests;

/// <summary>The editor's "Connected apps" page talking to a running deck over the control pipe.</summary>
[Collection("pipe")] // one pipe name per machine
public sealed class ConnectLiveTests : IAsyncDisposable
{
    private static readonly DeviceModel Model = DeviceModels.Find(0x0300, 0x3002)!;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "deck-connect-live-" + Guid.NewGuid().ToString("N"));
    private IHost? _host;

    private sealed class Yes : IConnectApproval
    {
        public Task<bool> AskAsync(ConnectApprovalRequest request, CancellationToken ct) => Task.FromResult(true);
    }

    private async Task<(ConnectHub Hub, DeckPaths Paths)> StartAsync()
    {
        Directory.CreateDirectory(_root);
        var profile = Path.Combine(_root, "profile.json");
        File.WriteAllText(profile, """{ "pages": { "main": { "keys": [] } } }""");
        var paths = new DeckPaths(profile, Path.Combine(_root, "data"));
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IConnectApproval>(new Yes());
        builder.Services.AddDeckRuntime(paths, new FakeDeviceSource(Model));
        builder.Services.AddHostedService<ControlPipe>();
        _host = builder.Build();
        await _host.StartAsync();
        var hub = _host.Services.GetRequiredService<ConnectHub>();
        await hub.RegisterAsync(new RegisterRequest { App = "demo", Name = "Demo" }, null, default);
        hub.SetActions("demo", [new ConnectActionDef { Id = "hi", Name = "Hi" }]);
        return (hub, paths);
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
    public async Task The_pipe_lists_allowed_apps_and_removes_them()
    {
        var (hub, _) = await StartAsync();
        using var client = new DeckClient();
        var list = await client.SendAsync(new DeckRequest("connect.list"), 2000);
        var app = Assert.Single(list!.Apps!);
        Assert.Equal(("demo", "Demo", false, 1), (app.App, app.Name, app.Online, app.Actions));

        Assert.False((await client.SendAsync(new DeckRequest("connect.revoke", Name: "nobody")))!.Ok);
        Assert.True((await client.SendAsync(new DeckRequest("connect.revoke", Name: "demo")))!.Ok);
        Assert.Empty(hub.Connected());
        Assert.Empty(hub.Actions);
    }

    [Fact]
    public async Task The_settings_window_lists_apps_and_removes_one_after_a_second_click()
    {
        var (hub, paths) = await StartAsync();
        await HeadlessApp.Session.Dispatch(async () =>
        {
            using var session = new EditorSession(paths, new ActionCatalogView(connectDirectory: paths.ConnectAppsDirectory));
            var window = new SettingsWindow(session);
            window.Show();
            window.Show(SettingsTab.Apps);

            async Task<Button?> FindRemove()
            {
                for (var i = 0; i < 100; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    if (window.GetLogicalDescendantsOfType<Button>().FirstOrDefault(b => b.Name == "Remove_demo") is { } b)
                        return b;
                    await Task.Delay(50);
                }
                return null;
            }

            var remove = await FindRemove();
            Assert.NotNull(remove);
            Assert.Contains(window.GetLogicalDescendantsOfType<TextBlock>(), t => t.Text == "Demo");
            remove!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotEmpty(hub.Connected()); // the first click only asks
            Assert.Equal("Click again to remove", remove.Content);
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var i = 0; i < 100 && hub.Connected().Count > 0; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(50);
            }
            Assert.Empty(hub.Connected());
            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task The_shelf_shows_that_an_app_is_not_running_and_removes_it()
    {
        var (hub, paths) = await StartAsync();
        await HeadlessApp.Session.Dispatch(async () =>
        {
            using var session = new EditorSession(paths, new ActionCatalogView(connectDirectory: paths.ConnectAppsDirectory));
            session.SetAction(Dockhand.Device.Control.Key(0), "app.demo.hi");
            var window = new MainWindow(session);
            window.Show();
            T? Find<T>(string name) where T : Avalonia.Controls.Control => window.GetLogicalDescendantsOfType<T>().FirstOrDefault(c => c.Name == name);
            async Task Until(Func<bool> done)
            {
                for (var i = 0; i < 200 && !done(); i++)
                {
                    await session.PollAsync();
                    await session.RefreshAppsAsync();
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(25);
                }
                Assert.True(done());
            }

            // Allowed, but not connected right now.
            await Until(() => Find<Border>("Offline") is not null);
            Find<Button>("Group_app:demo")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Find<TextBlock>("AppStatus")?.Text == "Not running");

            Find<Button>("RemoveApp")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotEmpty(hub.Connected()); // the first click only asks
            Find<Button>("RemoveApp")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => Find<Button>("Tile_Action_app.demo.hi") is null && Find<Button>("Group_app:demo") is null);
            Assert.Empty(hub.Connected());
            Assert.Equal("app.demo.hi", session.SlotOf(Dockhand.Device.Control.Key(0))!.Action); // its key stays
            window.Close();
            return true;
        }, CancellationToken.None);
    }
}
