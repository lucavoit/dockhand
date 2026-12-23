using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dockhand.Core;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Connect;
using Dockhand.Core.Runtime;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dockhand.Tests;

/// <summary>Dockhand Connect: schema checks, the HTTP interface, approval, events and the editor's view.</summary>
public sealed class ConnectTests : IAsyncDisposable
{
    private static readonly DeviceModel Model = DeviceModels.Find(0x0300, 0x1003)!;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "deck-connect-" + Guid.NewGuid().ToString("N"));
    private readonly FakeDeviceSource _device = new(Model);
    private readonly FakeApproval _approval = new();
    private IHost? _host;

    private sealed class FakeApproval : IConnectApproval
    {
        public bool Answer { get; set; } = true;
        public List<ConnectApprovalRequest> Asked { get; } = [];

        public Task<bool> AskAsync(ConnectApprovalRequest request, CancellationToken ct)
        {
            Asked.Add(request);
            return Task.FromResult(Answer);
        }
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

    private async Task<IHost> StartAsync(string profileJson, int? port = null)
    {
        Directory.CreateDirectory(_root);
        var profilePath = Path.Combine(_root, "profile.json");
        File.WriteAllText(profilePath, profileJson);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IConnectApproval>(_approval);
        builder.Services.AddDeckRuntime(new DeckPaths(profilePath, Path.Combine(_root, "data")), _device);
        if (port is not null)
            builder.Services.AddHostedService<ConnectServer>();
        _host = builder.Build();
        await _host.StartAsync();
        return _host;
    }

    private static ConnectServer Server(IHost host) =>
        new(host.Services.GetRequiredService<ConnectHub>(), host.Services.GetRequiredService<ProfileStore>(), NullLogger<ConnectServer>.Instance);

    private static ConnectServer.Request Req(string method, string path, string body = "", string? token = null, string host = "127.0.0.1:8766", bool origin = false)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = host };
        if (token is not null)
            headers["Authorization"] = "Bearer " + token;
        if (origin)
            headers["Origin"] = "http://evil.example";
        return new ConnectServer.Request(method, path, headers, body);
    }

    private static JsonNode Body((int Status, byte[] Body) r) => JsonNode.Parse(r.Body)!;

    private const string Actions = """
        { "actions": [ {
            "id": "start", "name": "Start build", "icon": "play", "live": true,
            "options": [
              { "key": "project", "label": "Project", "type": "choice", "required": true,
                "choices": [ {"value":"web","label":"Website"}, {"value":"api"} ], "default": "web" },
              { "key": "timeout", "label": "Timeout", "type": "integer", "min": 1, "max": 100, "default": 30 },
              { "key": "clean", "label": "Clean", "type": "toggle" },
              { "key": "accent", "label": "Accent", "type": "color" }
            ] } ] }
        """;

    private const string Empty = """{ "pages": { "main": { "keys": [] } } }""";

    // ---- schema ---------------------------------------------------------------------

    [Fact]
    public void Options_are_fitted_to_the_schema()
    {
        var def = JsonSerializer.Deserialize<List<ConnectActionDef>>(JsonNode.Parse(Actions)!["actions"]!.ToJsonString(), ConnectJson.Options)!;
        ConnectValidator.CheckActions(def);
        var saved = JsonDocument.Parse("""{ "project": "nope", "timeout": 5000, "clean": "yes", "accent": "#ff0000", "other": 1 }""").RootElement;
        var fitted = ConnectValidator.Normalize(def[0], saved);
        Assert.Equal("web", fitted["project"]!.GetValue<string>());   // not a listed choice: default
        Assert.Equal(100, fitted["timeout"]!.GetValue<long>());       // clamped
        Assert.False(fitted.ContainsKey("clean"));                    // wrong type, no default: left out
        Assert.Equal("#ff0000", fitted["accent"]!.GetValue<string>());
        Assert.False(fitted.ContainsKey("other"));                    // unknown keys never reach the app

        var none = ConnectValidator.Normalize(def[0], null);
        Assert.Equal(30, none["timeout"]!.GetValue<long>());
    }

    [Theory]
    [InlineData("""{"actions":[{"id":"Bad Id","name":"x"}]}""")]
    [InlineData("""{"actions":[{"id":"a","name":"x"},{"id":"a","name":"y"}]}""")]
    [InlineData("""{"actions":[{"id":"a","name":""}]}""")]
    [InlineData("""{"actions":[{"id":"a","name":"x","placement":"sideways"}]}""")]
    [InlineData("""{"actions":[{"id":"a","name":"x","options":[{"key":"k","type":"weird"}]}]}""")]
    [InlineData("""{"actions":[{"id":"a","name":"x","options":[{"key":"k","type":"choice"}]}]}""")]
    [InlineData("""{"actions":[{"id":"a","name":"x","options":[{"key":"k","type":"integer","default":"text"}]}]}""")]
    [InlineData("""{"actions":[{"id":"a","name":"x","options":[{"key":"k","type":"text"},{"key":"K","type":"text"}]}]}""")]
    public void Bad_action_lists_are_refused(string json)
    {
        var actions = JsonSerializer.Deserialize<ActionsBox>(json, ConnectJson.Options)!.Actions!;
        Assert.Throws<ConnectException>(() => ConnectValidator.CheckActions(actions));
    }

    private sealed class ActionsBox
    {
        public List<ConnectActionDef>? Actions { get; set; }
    }

    [Fact]
    public void State_merges_and_cleans_what_apps_send()
    {
        var first = ConnectValidator.MergeState(null, JsonDocument.Parse("""{"title":"Build","value":"68%","progress":2,"color":"#34d399"}""").RootElement);
        Assert.Equal(1, first.Progress);
        var second = ConnectValidator.MergeState(first, JsonDocument.Parse("""{"value":null,"badge":"3"}""").RootElement);
        Assert.Equal("Build", second.Title);
        Assert.Null(second.Value);
        Assert.Equal("3", second.Badge);
        Assert.Throws<ConnectException>(() => ConnectValidator.MergeState(null, JsonDocument.Parse("""{"color":"red"}""").RootElement));
        Assert.Throws<ConnectException>(() => ConnectValidator.MergeState(null, JsonDocument.Parse("""{"progress":"half"}""").RootElement));
    }

    [Theory]
    [InlineData(@"""C:\Program Files\My Tool\tool.exe"" --background", @"C:\Program Files\My Tool\tool.exe", "--background")]
    [InlineData("tool.exe --a --b", "tool.exe", "--a --b")]
    [InlineData("tool.exe", "tool.exe", "")]
    public void Launch_commands_are_split_into_program_and_arguments(string command, string file, string args) =>
        Assert.Equal((file, args), ConnectHub.SplitCommand(command));

    // ---- the HTTP interface ------------------------------------------------------------

    [Fact]
    public async Task An_app_registers_declares_actions_and_pushes_state()
    {
        var host = await StartAsync(Empty);
        var server = Server(host);
        var hub = host.Services.GetRequiredService<ConnectHub>();

        // no token, no entry
        Assert.Equal(401, (await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", Actions), 8766, default)).Status);

        var registered = await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","name":"Demo","callback":"http://127.0.0.1:5123/hook"}"""), 8766, default);
        Assert.Equal(200, registered.Status);
        var token = Body(registered)["token"]!.GetValue<string>();
        Assert.Single(_approval.Asked);
        Assert.Equal("Demo", _approval.Asked[0].Name);

        Assert.Equal(401, (await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", Actions, "wrong"), 8766, default)).Status);
        Assert.Equal(401, (await server.HandleAsync(Req("PUT", "/v1/apps/other/actions", Actions, token), 8766, default)).Status); // a token opens only its own app

        var put = await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", Actions, token), 8766, default);
        Assert.Equal(200, put.Status);
        var reg = hub.Actions.Single();
        Assert.Equal("app.demo.start", reg.Id);
        Assert.Equal("Demo", reg.Group);
        Assert.Equal(4, reg.Fields!.Count);
        Assert.Equal(SettingKind.Choice, reg.Fields[0].Kind);
        Assert.Equal(["web", "api"], reg.Fields[0].Choices);

        var bad = await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", """{"actions":[{"id":"x y","name":"x"}]}""", token), 8766, default);
        Assert.Equal(400, bad.Status);
        Assert.Equal("invalid", Body(bad)["error"]!["code"]!.GetValue<string>());
        Assert.Single(hub.Actions); // the refused list changed nothing

        Assert.Equal(200, (await server.HandleAsync(Req("PUT", "/v1/apps/demo/instances/main%3Akey0/state", """{"value":"68%","progress":0.68}""", token), 8766, default)).Status);
        Assert.Equal("68%", hub.StateOf("demo", "main:key0")!.Value);
        Assert.Equal(200, (await server.HandleAsync(Req("PUT", "/v1/apps/demo/state", """{"title":"All"}""", token), 8766, default)).Status);
        Assert.Equal("All", hub.StateOf("demo", "main:key0")!.Title);
    }

    [Fact]
    public async Task Browsers_and_foreign_hosts_are_kept_out()
    {
        var host = await StartAsync(Empty);
        var server = Server(host);
        Assert.Equal(403, (await server.HandleAsync(Req("GET", "/v1", origin: true), 8766, default)).Status);
        Assert.Equal(403, (await server.HandleAsync(Req("GET", "/v1", host: "evil.example:8766"), 8766, default)).Status);
        Assert.Equal(200, (await server.HandleAsync(Req("GET", "/v1", host: "localhost:8766"), 8766, default)).Status);
        Assert.Equal(400, (await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","callback":"http://example.com/x"}"""), 8766, default)).Status);
        Assert.Equal(400, (await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"Not Valid"}"""), 8766, default)).Status);
        Assert.Empty(_approval.Asked); // nothing invalid ever reaches the person
    }

    [Fact]
    public async Task A_refused_app_is_not_asked_again_at_once_and_changed_details_ask_again()
    {
        var host = await StartAsync(Empty);
        var server = Server(host);
        _approval.Answer = false;
        Assert.Equal(403, (await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo"}"""), 8766, default)).Status);
        Assert.Equal(403, (await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo"}"""), 8766, default)).Status);
        Assert.Single(_approval.Asked); // the second try did not bother the person

        var allowed = new ConnectTests();
        await using (allowed)
        {
            var host2 = await allowed.StartAsync(Empty);
            var server2 = Server(host2);
            var token = Body(await server2.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","launch":"C:\\a.exe"}"""), 8766, default))["token"]!.GetValue<string>();
            // same details with the token: no question
            Assert.Equal(200, (await server2.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","launch":"C:\\a.exe"}""", token), 8766, default)).Status);
            Assert.Single(allowed._approval.Asked);
            // a different launch command is a new deal
            Assert.Equal(200, (await server2.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","launch":"C:\\other.exe"}""", token), 8766, default)).Status);
            Assert.Equal(2, allowed._approval.Asked.Count);
            Assert.True(allowed._approval.Asked[1].Replacing);
        }
    }

    [Fact]
    public async Task Tokens_survive_a_restart_and_can_be_revoked()
    {
        var host = await StartAsync(Empty);
        var server = Server(host);
        var token = Body(await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","name":"Demo"}"""), 8766, default))["token"]!.GetValue<string>();
        await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", Actions, token), 8766, default);
        var saved = File.ReadAllText(Path.Combine(_root, "data", "connect", "tokens.json"));
        Assert.DoesNotContain(token, saved); // only a hash is kept

        var again = new ConnectHub(new DeckPaths(Path.Combine(_root, "profile.json"), Path.Combine(_root, "data")), _approval, NullLogger<ConnectHub>.Instance);
        Assert.True(again.Authenticate("demo", token));
        Assert.False(again.Authenticate("demo", token + "x"));
        Assert.Single(again.Actions);

        Assert.True(again.Revoke("demo"));
        Assert.False(again.Authenticate("demo", token));
        Assert.Empty(again.Actions);
        Assert.False(File.Exists(Path.Combine(_root, "data", "connect", "apps", "demo.json")));
    }

    // ---- keys on the deck ----------------------------------------------------------------

    [Fact]
    public async Task A_press_reaches_the_app_with_the_options_of_that_key()
    {
        var host = await StartAsync("""
            { "pages": { "main": { "keys": [ { "action": "app.demo.start", "settings": { "project": "api", "timeout": 7 } } ] } } }
            """);
        var server = Server(host);
        var hub = host.Services.GetRequiredService<ConnectHub>();
        var token = Body(await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","name":"Demo"}"""), 8766, default))["token"]!.GetValue<string>();
        var events = hub.Subscribe("demo", out var close);
        await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", Actions, token), 8766, default);

        async Task<JsonNode> Next(string kind)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var line = await events.ReadAsync(cts.Token);
                var node = JsonNode.Parse(line)!;
                if (node["event"]!.GetValue<string>() == kind)
                    return node;
            }
        }

        var appear = await Next("appear");
        Assert.Equal("start", appear["action"]!.GetValue<string>());
        Assert.Equal("main:key0", appear["instance"]!.GetValue<string>());
        Assert.Equal("api", appear["options"]!["project"]!.GetValue<string>());

        await Wait.Until(() => _device.Stream is not null);
        _device.Stream!.Press(0x01);
        var press = await Next("press");
        Assert.Equal("api", press["options"]!["project"]!.GetValue<string>());
        Assert.Equal(7, press["options"]!["timeout"]!.GetValue<long>());
        Assert.Equal("key", press["control"]!["type"]!.GetValue<string>());
        Assert.Equal(0, press["control"]!["index"]!.GetValue<int>());
        close();
    }

    [Fact]
    public async Task A_press_while_the_app_is_not_listening_does_nothing_but_alert()
    {
        var host = await StartAsync("""{ "pages": { "main": { "keys": [ { "action": "app.demo.start" } ] } } }""");
        var server = Server(host);
        var hub = host.Services.GetRequiredService<ConnectHub>();
        var token = Body(await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo"}"""), 8766, default))["token"]!.GetValue<string>();
        await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", Actions, token), 8766, default);
        Assert.False(hub.IsOnline("demo"));
        Assert.False(await hub.EnsureOnlineAsync("demo", TimeSpan.FromMilliseconds(300)));
    }

    // ---- over a real socket --------------------------------------------------------------------

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task The_server_speaks_http_and_streams_events()
    {
        var port = FreePort();
        await StartAsync($$"""{ "connect": { "port": {{port}} }, "pages": { "main": { "keys": [] } } }""", port);
        await Wait.Until(() => host_listening(port));
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

        var reg = await http.PostAsync("/v1/apps", new StringContent("""{"app":"demo","name":"Demo"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);
        var token = JsonNode.Parse(await reg.Content.ReadAsStringAsync())!["token"]!.GetValue<string>();

        var request = new HttpRequestMessage(HttpMethod.Get, "/v1/apps/demo/events");
        request.Headers.Authorization = new("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var line = await reader.ReadLineAsync(cts.Token);
        Assert.StartsWith("data: ", line);
        Assert.Equal("hello", JsonNode.Parse(line![6..])!["event"]!.GetValue<string>());

        var browser = new HttpRequestMessage(HttpMethod.Get, "/v1");
        browser.Headers.Add("Origin", "http://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(browser)).StatusCode);

        static bool host_listening(int p)
        {
            try
            {
                using var c = new TcpClient();
                c.Connect(IPAddress.Loopback, p);
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }
    }

    [Fact]
    public async Task Chunked_request_bodies_are_understood_and_too_large_ones_refused()
    {
        var port = FreePort();
        await StartAsync($$"""{ "connect": { "port": {{port}} }, "pages": { "main": { "keys": [] } } }""", port);
        await Wait.Until(() => Listening(port));

        async Task<string> Raw(string request)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            var stream = client.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await reader.ReadToEndAsync();
        }

        var json = """{"app":"demo","name":"Chunky"}""";
        var half = json.Length / 2;
        var chunked = $"POST /v1/apps HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nContent-Type: application/json\r\nTransfer-Encoding: chunked\r\n\r\n"
            + $"{half:x}\r\n{json[..half]}\r\n{json.Length - half:x};ext=1\r\n{json[half..]}\r\n0\r\n\r\n";
        var reply = await Raw(chunked);
        Assert.StartsWith("HTTP/1.1 200", reply);
        Assert.Equal("Chunky", _approval.Asked.Single().Name);

        var huge = $"POST /v1/apps HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nTransfer-Encoding: chunked\r\n\r\n{300_000:x}\r\n";
        Assert.Equal("", await Raw(huge)); // refused: the connection closes without an answer
    }

    // ---- the editor ----------------------------------------------------------------------------

    [Fact]
    public async Task The_editor_sees_app_actions_from_the_saved_files()
    {
        var host = await StartAsync(Empty);
        var server = Server(host);
        var token = Body(await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","name":"Demo"}"""), 8766, default))["token"]!.GetValue<string>();
        await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", Actions, token), 8766, default);

        using var catalog = new Dockhand.Editor.ActionCatalogView(connectDirectory: Path.Combine(_root, "data", "connect", "apps"));
        var reg = catalog.Registry.Get("app.demo.start")!;
        Assert.Equal("Start build", reg.DisplayName);
        Assert.Contains(reg, catalog.For(Control.Key(0)));
        Assert.Equal(4, catalog.Fields("app.demo.start").Count);
        Assert.NotEmpty(catalog.Preview(new Slot { Action = "app.demo.start" })); // draws without the app running
        Assert.NotNull(catalog.Registry.Find("app.demo.start"));
        Assert.Null(catalog.Registry.Find("app.nobody.start"));
    }

    // ---- the C# sample connector -----------------------------------------------------------------

    [Fact]
    public async Task The_csharp_sample_connector_registers_declares_listens_and_pushes()
    {
        var port = FreePort();
        var host = await StartAsync($$"""
            { "connect": { "port": {{port}} }, "pages": { "main": { "keys": [ { "action": "app.csharp-sample.timer" } ] } } }
            """, port);
        await Wait.Until(() => Listening(port));
        var hub = host.Services.GetRequiredService<ConnectHub>();
        var tokenFile = Path.Combine(_root, "token.txt");
        using var dock = new DockhandConnectSample.DockhandConnection("csharp-sample", "C# sample", tokenFile, port);
        await dock.RegisterAsync();
        Assert.True(File.Exists(tokenFile));
        await dock.DeclareActionsAsync(
        [
            new DockhandConnectSample.ActionDef("timer", "Timer") with
            {
                Live = true,
                Options = [DockhandConnectSample.OptionDef.Integer("seconds", "Seconds", 1, 3600, 10), DockhandConnectSample.OptionDef.Color("accent", "Colour", "#f59e0b")],
            },
        ]);
        await dock.SetListAsync("scenes", [new DockhandConnectSample.ListItem("day", "Daylight", "sun")]);
        Assert.Equal("Daylight", hub.List("csharp-sample", "scenes")![0].Label);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var events = dock.EventsAsync(cts.Token).GetAsyncEnumerator(cts.Token);
        async Task<DockhandConnectSample.DockhandEvent> Next(string kind)
        {
            while (await events.MoveNextAsync())
                if (events.Current.Kind == kind)
                    return events.Current;
            throw new InvalidOperationException("The stream ended before '" + kind + "'.");
        }

        await Next("hello");
        var appear = await Next("appear"); // the key was unknown when Dockhand started; declaring made it real
        Assert.Equal("timer", appear.Action);
        Assert.Equal(10, appear.OptionInt("seconds"));

        await Wait.Until(() => _device.Stream is not null);
        _device.Stream!.Press(0x01);
        var press = await Next("press");
        Assert.Equal(appear.Instance, press.Instance);
        Assert.Equal("#f59e0b", press.Option("accent"));

        await dock.PushStateAsync(press.Instance, new DockhandConnectSample.KeyState { Title = "Timer", Value = "5s", Progress = 0.5, Busy = true });
        var state = hub.StateOf("csharp-sample", press.Instance!)!;
        Assert.Equal(("5s", 0.5, true), (state.Value, state.Progress, state.Busy));
        var done = new DockhandConnectSample.KeyState { Title = "Done" };
        done.Clear.UnionWith(["value", "progress"]);
        await dock.PushStateAsync(press.Instance, done);
        state = hub.StateOf("csharp-sample", press.Instance!)!;
        Assert.Null(state.Value);
        Assert.Null(state.Progress);
        Assert.Equal("Done", state.Title);

        var bad = await Assert.ThrowsAsync<DockhandConnectSample.DockhandException>(() => dock.DeclareActionsAsync([new DockhandConnectSample.ActionDef("Bad Id", "x")]));
        Assert.Equal("invalid", bad.Code);

        await dock.ForgetAsync();
        Assert.False(hub.Authenticate("csharp-sample", "anything"));
        Assert.Empty(hub.Actions);
        Assert.False(File.Exists(tokenFile));
    }

    private static bool Listening(int p)
    {
        try
        {
            using var c = new TcpClient();
            c.Connect(IPAddress.Loopback, p);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    // ---- lists as menus ------------------------------------------------------------------------------

    [Fact]
    public async Task A_menu_of_an_app_list_sends_the_pick_to_the_app()
    {
        var host = await StartAsync(Empty);
        var server = Server(host);
        var hub = host.Services.GetRequiredService<ConnectHub>();
        var token = Body(await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","name":"Demo"}"""), 8766, default))["token"]!.GetValue<string>();
        await server.HandleAsync(Req("PUT", "/v1/apps/demo/lists/scenes", """{"items":[{"value":"day","label":"Daylight","icon":"sun"},{"value":"movie"}]}""", token), 8766, default);

        var menu = new Dockhand.Actions.Popups.AppListMenu(hub);
        menu.Bind("Scenes", new DeckMenu { Show = "app", Source = "demo/scenes" });
        var events = hub.Subscribe("demo", out var close);
        Assert.Equal("Daylight", menu.Selected);
        menu.Turn(1);
        Assert.Equal("movie", menu.Selected);
        var work = menu.Choose(pressed: true);
        Assert.NotNull(work);
        await work!();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var node = JsonNode.Parse(await events.ReadAsync(cts.Token))!;
            if (node["event"]!.GetValue<string>() != "pick")
                continue;
            Assert.Equal("scenes", node["list"]!.GetValue<string>());
            Assert.Equal("movie", node["value"]!.GetValue<string>());
            Assert.Equal("Scenes", node["menu"]!.GetValue<string>());
            break;
        }
        close();

        // Without an app that listens, picking fails with a reason instead of doing nothing.
        var offline = new Dockhand.Actions.Popups.AppListMenu(hub);
        offline.Bind("Scenes", new DeckMenu { Show = "app", Source = "demo/scenes" });
        var failing = offline.Choose(pressed: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing!());

        var nothing = new Dockhand.Actions.Popups.AppListMenu(hub);
        nothing.Bind("Scenes", new DeckMenu { Show = "app" });
        Assert.Null(nothing.Selected);
        Assert.Null(nothing.Choose(pressed: true));
    }

    [Fact]
    public async Task Connect_actions_are_listed_in_menus_with_their_name_and_icon()
    {
        var host = await StartAsync(Empty);
        var server = Server(host);
        var token = Body(await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","name":"Demo"}"""), 8766, default))["token"]!.GetValue<string>();
        await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", Actions, token), 8766, default);
        var registry = host.Services.GetRequiredService<ActionRegistry>();
        var entry = new Slot { Action = "app.demo.start", Settings = JsonDocument.Parse("""{"accent":"#ff0000"}""").RootElement };
        var (face, kind) = Dockhand.Actions.Popups.OwnMenu.FaceOf(entry, registry, host.Services);
        Assert.Equal("Start build", face.Label);
        Assert.Equal("Start build", kind);
        Assert.NotNull(face.Icon);
    }

    // ---- the picture of a key and its press are two things -----------------------------------------------

    public sealed class FaceAction : DeckAction
    {
        public override void Render(Dockhand.Core.Rendering.KeyCanvas c) => c.Clear(SkiaSharp.SKColors.Lime);
    }

    public sealed class PressAction : DeckAction
    {
        public static int Presses;
        public override Task OnKeyDownAsync() { Interlocked.Increment(ref Presses); return Task.CompletedTask; }
        public override void Render(Dockhand.Core.Rendering.KeyCanvas c) => c.Clear(SkiaSharp.SKColors.Red);
    }

    private static bool Is(byte[] jpeg, SkiaSharp.SKColor expected)
    {
        using var bitmap = SkiaSharp.SKBitmap.Decode(jpeg);
        if (bitmap is null)
            return false; // a frame that has not fully arrived yet
        var c = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
        return Math.Abs(c.Red - expected.Red) < 30 && Math.Abs(c.Green - expected.Green) < 30 && Math.Abs(c.Blue - expected.Blue) < 30;
    }

    [Fact]
    public async Task A_key_shows_one_action_and_does_another()
    {
        PressAction.Presses = 0;
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "profile.json"), """
            { "pages": { "main": { "keys": [
                { "action": "test.press", "display": { "action": "test.face" } },
                { "action": "test.press" },
                { "action": "test.press", "display": { "action": "" } } ] } } }
            """);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(Path.Combine(_root, "profile.json"), Path.Combine(_root, "data")), _device);
        builder.Services.AddDeckAction<PressAction>("test.press");
        builder.Services.AddDeckAction<FaceAction>("test.face", placement: ActionPlacement.Screen);
        _host = builder.Build();
        await _host.StartAsync();

        byte[]? Last(int key) => _device.Stream?.Frames(Model.PacketSize).LastOrDefault(f => f.Key == key).Jpeg;
        await Wait.Until(() => Last(0) is { } f0 && Is(f0, SkiaSharp.SKColors.Lime) && Last(1) is { } f1 && Is(f1, SkiaSharp.SKColors.Red)
            && Last(2) is { } f2 && Is(f2, SkiaSharp.SKColors.Red), // "" on key 3 means: the action itself
            because: "key 1 shows the face, keys 2 and 3 their own action");

        _device.Stream!.Press(0x01); // the key that shows the face still does the press
        await Wait.Until(() => PressAction.Presses == 1);
    }

    [Fact]
    public async Task An_action_can_come_with_its_own_picture_which_the_key_may_override()
    {
        var host = await StartAsync("""
            { "pages": { "main": { "keys": [
                { "action": "app.demo.start", "settings": { "project": "api" } },
                { "action": "app.demo.start", "display": { "action": "" } },
                { "action": "app.demo.start", "display": { "action": "app.demo.face", "settings": { "project": "web" } } } ] } } }
            """);
        var server = Server(host);
        var hub = host.Services.GetRequiredService<ConnectHub>();
        var token = Body(await server.HandleAsync(Req("POST", "/v1/apps", """{"app":"demo","name":"Demo"}"""), 8766, default))["token"]!.GetValue<string>();
        var events = hub.Subscribe("demo", out var close);
        var list = """
            { "actions": [
              { "id": "start", "name": "Start", "display": "face", "options": [ { "key": "project", "label": "Project", "type": "text" } ] },
              { "id": "face", "name": "Face", "placement": "screen", "live": true, "options": [ { "key": "project", "label": "Project", "type": "text" } ] } ] }
            """;
        Assert.Equal(200, (await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", list, token), 8766, default)).Status);

        var registry = host.Services.GetRequiredService<ActionRegistry>();
        var profile = host.Services.GetRequiredService<ProfileStore>().Current;
        var keys = profile.Pages["main"].Keys;
        var preset = registry.DisplayOf(keys[0]!)!;
        Assert.Equal("app.demo.face", preset.Action);
        Assert.Equal("api", preset.Settings!.Value.GetProperty("project").GetString()); // shares the key's options
        Assert.Null(registry.DisplayOf(keys[1]!));                                       // "the action itself"
        Assert.Equal("web", registry.DisplayOf(keys[2]!)!.Settings!.Value.GetProperty("project").GetString());

        // Both actions of key 1 tell the app they are on that key.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var seen = new HashSet<string>();
        while (!(seen.Contains("start@main:key0") && seen.Contains("face@main:key0")))
        {
            var node = JsonNode.Parse(await events.ReadAsync(cts.Token))!;
            if (node["event"]!.GetValue<string>() == "appear")
                seen.Add($"{node["action"]}@{node["instance"]}");
        }
        close();

        // Bad preset ids are refused.
        var bad = """{ "actions": [ { "id": "a", "name": "A", "display": "a" } ] }""";
        Assert.Equal(400, (await server.HandleAsync(Req("PUT", "/v1/apps/demo/actions", bad, token), 8766, default)).Status);
    }

    [Fact]
    public void The_editor_changes_the_picture_and_the_press_separately()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "profile.json");
        File.WriteAllText(path, """{ "pages": { "main": { "keys": [] } } }""");
        using var session = new Dockhand.Editor.EditorSession(new DeckPaths(path, Path.Combine(_root, "data")));
        var key = Control.Key(0);
        session.SetAction(key, "system.text");
        session.SetDisplay(key, "info.clock");
        Assert.Equal("info.clock", session.SlotOf(key)!.Display!.Action);

        session.SetAction(key, "system.url");                       // another press keeps the picture
        Assert.Equal(("system.url", "info.clock"), (session.SlotOf(key)!.Action, session.SlotOf(key)!.Display!.Action));
        session.SetAction(key, null);                               // no press at all, still a picture
        Assert.Equal("info.clock", session.SlotOf(key)!.Display!.Action);

        session.SetDisplay(key, "");
        Assert.Equal("", session.SlotOf(key)!.Display!.Action);
        session.SetDisplay(key, null);                              // back to the default: nothing is left on the key
        Assert.Null(session.SlotOf(key));
    }
}
