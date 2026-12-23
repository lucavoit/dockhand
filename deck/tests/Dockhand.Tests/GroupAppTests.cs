using System.Text.Json;
using Dockhand.Core;
using Dockhand.Core.Connect;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Dockhand.Core.Configuration;
using Dockhand.Core.Runtime;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dockhand.Tests;

/// <summary>A group that shows what a connected app's action says, across keys that have no action of their own.</summary>
public sealed class GroupAppTests : IAsyncDisposable
{
    private static readonly DeviceModel Model = DeviceModels.Find(0x0300, 0x3002)!;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "deck-group-app-" + Guid.NewGuid().ToString("N"));
    private readonly FakeDeviceSource _device = new(Model);
    private IHost? _host;

    private sealed class Yes : IConnectApproval
    {
        public Task<bool> AskAsync(ConnectApprovalRequest request, CancellationToken ct) => Task.FromResult(true);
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
    public async Task The_group_follows_the_apps_state_on_keys_without_an_action()
    {
        Directory.CreateDirectory(_root);
        var profile = Path.Combine(_root, "profile.json");
        File.WriteAllText(profile, """
            { "pages": { "main": {
                "groups": [ { "column": 0, "row": 0, "columns": 2, "rows": 1, "show": "app" } ],
                "keys": [ { "action": "app.demo.live" } ] } } }
            """);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IConnectApproval>(new Yes());
        builder.Services.AddDeckRuntime(new DeckPaths(profile, Path.Combine(_root, "data")), _device);
        _host = builder.Build();
        await _host.StartAsync();
        var hub = _host.Services.GetRequiredService<ConnectHub>();
        await hub.RegisterAsync(new RegisterRequest { App = "demo", Name = "Demo" }, null, default);
        hub.SetActions("demo", [new ConnectActionDef { Id = "live", Name = "Live", Placement = "screen", Live = true }]);

        byte[]? Last(int key) => _device.Stream?.Frames(Model.PacketSize).LastOrDefault(f => f.Key == key).Jpeg;
        await Wait.Until(() => Last(1) is not null, because: "key 1 has no action but belongs to the group");
        var before = Last(1)!;

        hub.PushState("demo", null, JsonDocument.Parse("""{ "title": "Build", "value": "7 left", "color": "#22d3ee" }""").RootElement);
        await Wait.Until(() => Last(1) is { } now && !now.SequenceEqual(before), timeoutMs: 8000, because: "the value reaches the key without an action");

        var first = Last(1)!;
        hub.PushState("demo", null, JsonDocument.Parse("""{ "value": "6 left" }""").RootElement);
        await Wait.Until(() => Last(1) is { } now && !now.SequenceEqual(first), timeoutMs: 8000, because: "and follows the next push");
    }
}
