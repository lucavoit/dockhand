using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Dockhand.Core;
using Dockhand.Core.Configuration;
using Dockhand.Core.Remote;
using Dockhand.Core.Runtime;
using Dockhand.Device;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dockhand.Tests;

/// <summary>Popup hotkey, phone remote, profile export/import, backups and key press stats.</summary>
public sealed class Stage2Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "deck-s2-" + Guid.NewGuid().ToString("N"));

    public Stage2Tests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    // ---- key press stats -------------------------------------------------------------

    [Fact]
    public void Stats_count_presses_and_start_over_when_the_action_changes()
    {
        var path = Path.Combine(_root, "stats.json");
        var stats = new PressStats(path);
        var key = new Control(ControlType.Key, 2);
        stats.Count("Main", key, "media.play");
        stats.Count("main", key, "media.play");
        Assert.Equal(2, stats.Get("main", key, "media.play")!.Count);

        stats.Count("main", key, "audio.mute");
        Assert.Equal(1, stats.Get("main", key, "audio.mute")!.Count);
        Assert.Null(stats.Get("main", key, "media.play"));

        stats.Save();
        var loaded = PressStats.Load(path)!;
        Assert.Equal(1, loaded.Keys["main/key 2"].Count);
    }

    [Fact]
    public void Unused_lists_set_up_keys_that_were_never_pressed()
    {
        var profile = ProfileJson.Parse("""
            { "pages": { "main": {
                "keys": [ { "action": "media.play" }, null, { "action": "audio.mute", "title": "Mute" } ],
                "knobs": [ { "action": "audio.volume" } ] } } }
            """);
        var stats = new PressStats(null);
        stats.Count("main", new Control(ControlType.Key, 0), "media.play");
        stats.Count("main", new Control(ControlType.Key, 2), "something.else"); // stale entry for a key that changed since

        var unused = PressStats.Unused(profile, stats.Current).ToList();
        Assert.Equal(2, unused.Count);
        Assert.Contains(unused, u => u.Control == new Control(ControlType.Key, 2) && u.Title == "Mute");
        Assert.Contains(unused, u => u.Control == new Control(ControlType.Knob, 0));
    }

    // ---- export / import ---------------------------------------------------------------

    [Fact]
    public void Export_and_import_carry_icon_files_along()
    {
        var icon = Path.Combine(_root, "my icon.png");
        File.WriteAllBytes(icon, [1, 2, 3, 4]);
        var json = $$"""
            { "pages": { "main": { "keys": [ { "action": "app.launch",
              "settings": { "icon": {{JsonSerializer.Serialize(icon)}}, "path": "C:\\does\\not\\exist.exe" } } ] } } }
            """;
        var archive = Path.Combine(_root, "out", "mine.dockhand");

        Assert.Equal(1, ProfileArchive.Export(json, archive));
        using (var zip = ZipFile.OpenRead(archive))
        {
            var exported = new StreamReader(zip.GetEntry("profile.json")!.Open()).ReadToEnd();
            Assert.DoesNotContain(_root, exported); // no local paths leak into the file
            Assert.Contains(ProfileArchive.AssetScheme, exported);
            Assert.Contains("does", exported); // a path to a missing file stays as it was
        }

        var imported = ProfileArchive.Import(archive, Path.Combine(_root, "assets"));
        var path = ProfileJson.Parse(imported).Pages["main"].Keys[0]!.Settings!.Value.GetProperty("icon").GetString()!;
        Assert.StartsWith(Path.Combine(_root, "assets"), path);
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(path));
    }

    [Fact]
    public void Import_refuses_paths_that_climb_out_of_the_assets_folder()
    {
        var archive = Path.Combine(_root, "evil.dockhand");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("profile.json").Open()))
                w.Write("""{ "pages": { "main": { "keys": [] } } }""");
            using (var w = new StreamWriter(zip.CreateEntry("assets/../../../evil.txt").Open()))
                w.Write("boo");
        }
        Assert.Throws<InvalidDataException>(() => ProfileArchive.Import(archive, Path.Combine(_root, "assets")));
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
    }

    [Fact]
    public void Only_pictures_travel_in_an_archive()
    {
        var script = Path.Combine(_root, "deploy.ps1");
        var program = Path.Combine(_root, "tool.exe");
        File.WriteAllText(script, "$token = 'secret'");
        File.WriteAllText(program, "MZ");
        var json = $$"""
            { "pages": { "main": { "keys": [
              { "action": "system.script", "settings": { "file": {{JsonSerializer.Serialize(script)}} } },
              { "action": "system.launch", "settings": { "path": {{JsonSerializer.Serialize(program)}} } } ] } } }
            """;
        var archive = Path.Combine(_root, "p.dockhand");
        File.WriteAllText(archive + ".tmp", "left over from a crash");
        Assert.Equal(0, ProfileArchive.Export(json, archive));
        var keys = ProfileJson.Parse(ProfileArchive.Import(archive, Path.Combine(_root, "assets"))).Pages["main"].Keys;
        Assert.Equal(script, keys[0]!.Settings!.Value.GetProperty("file").GetString());
        Assert.Equal(program, keys[1]!.Settings!.Value.GetProperty("path").GetString());

        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        using (var w = new StreamWriter(zip.CreateEntry("assets/evil.exe").Open()))
            w.Write("MZ");
        Assert.Throws<InvalidDataException>(() => ProfileArchive.Import(archive, Path.Combine(_root, "assets2")));
        Assert.False(File.Exists(Path.Combine(_root, "assets2", "evil.exe")));
    }

    [Fact]
    public void Import_refuses_a_broken_profile()
    {
        var archive = Path.Combine(_root, "broken.dockhand");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("profile.json").Open()))
            w.Write("{ not json");
        Assert.ThrowsAny<Exception>(() => ProfileArchive.Import(archive, Path.Combine(_root, "assets")));
        Assert.False(Directory.Exists(Path.Combine(_root, "assets")));
    }

    // ---- backups ----------------------------------------------------------------------

    [Fact]
    public void Backups_skip_unchanged_profiles_and_keep_only_the_newest()
    {
        var profile = Path.Combine(_root, "profile.json");
        var folder = Path.Combine(_root, "backups");
        var now = new DateTime(2026, 12, 21, 12, 0, 0);
        File.WriteAllText(profile, """{ "pages": { "main": { "keys": [] } } }""");

        Assert.NotNull(ProfileBackup.BackUp(profile, folder, keep: 2, now));
        Assert.Null(ProfileBackup.BackUp(profile, folder, keep: 2, now.AddMinutes(1))); // same content
        Assert.Single(Directory.GetFiles(folder));

        for (var i = 0; i < 3; i++)
        {
            File.WriteAllText(profile, $$"""{ "brightness": {{10 + i}}, "pages": { "main": { "keys": [] } } }""");
            Assert.NotNull(ProfileBackup.BackUp(profile, folder, keep: 2, now.AddMinutes(10 + i)));
        }
        var files = Directory.GetFiles(folder).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["profile-20261221-121100.dockhand", "profile-20261221-121200.dockhand"], files);
    }

    // ---- popup hotkey ------------------------------------------------------------------

#pragma warning disable CA1416 // pure parsing, no Win32 call
    [Theory]
    [InlineData("Ctrl+Alt+D", 0x3, 0x44)]
    [InlineData("win+shift+f1", 0xC, 0x70)]
    public void Popup_hotkey_parses(string text, int mods, int key) =>
        Assert.Equal((mods, key), Dockhand.Host.Tray.TrayIcon.ParseHotkey(text));

    [Theory]
    [InlineData("D")]           // no modifier: would steal a plain key
    [InlineData("Ctrl+Alt")]    // no key
    [InlineData("Ctrl+Banana")]
    public void Popup_hotkey_rejects(string text) =>
        Assert.Null(Dockhand.Host.Tray.TrayIcon.ParseHotkey(text));
#pragma warning restore CA1416

    // ---- phone remote ------------------------------------------------------------------

    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.20.1.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("::ffff:192.168.0.9", true)]
    [InlineData("fe80::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("2001:4860:4860::8888", false)]
    public void Remote_answers_only_the_local_network(string address, bool expected) =>
        Assert.Equal(expected, RemoteServer.IsLocalNetwork(IPAddress.Parse(address)));

    /// <summary>Its own counter: RuntimeTests runs in parallel and expects exact counts from its action.</summary>
    public sealed class RemotePressAction : Dockhand.Core.Actions.DeckAction
    {
        public static int Downs;
        public override Task OnKeyDownAsync() { Interlocked.Increment(ref Downs); return Task.CompletedTask; }
        public override void Render(Dockhand.Core.Rendering.KeyCanvas c) => c.Clear(SkiaSharp.SKColors.Red);
    }

    [Fact]
    public async Task Remote_needs_the_token_and_presses_keys()
    {
        var profilePath = Path.Combine(_root, "profile.json");
        File.WriteAllText(profilePath, """
            { "remote": { "enabled": true },
              "pages": { "main": { "keys": [ { "action": "test.counter" } ] }, "two": { "keys": [] } } }
            """);
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var device = new FakeDeviceSource(DeviceModels.Find(0x0300, 0x1003)!);
        builder.Services.AddDeckRuntime(new DeckPaths(profilePath, Path.Combine(_root, "data")), device);
        builder.Services.AddDeckAction<RemotePressAction>("test.counter");
        using var host = builder.Build();
        await host.StartAsync();
        try
        {
            var sp = host.Services;
            var server = new RemoteServer(sp.GetRequiredService<DeckRuntime>(), sp.GetRequiredService<ProfileStore>(),
                sp.GetRequiredService<DeckPaths>(), NullLogger<RemoteServer>.Instance);
            var token = server.Token;
            Assert.Equal(token, server.Token); // stable across reads
            Assert.Contains("#" + token, server.Link);

            RemoteServer.Request Req(string method, string path, string body = "", string? auth = null) =>
                new(method, path, new Dictionary<string, string>(),
                    auth is null ? new Dictionary<string, string>() : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["X-Dockhand-Token"] = auth },
                    body);

            Assert.StartsWith("200", server.Handle(Req("GET", "/")).Status); // the page itself has no secrets
            Assert.StartsWith("401", server.Handle(Req("GET", "/api/snapshot")).Status);
            Assert.StartsWith("401", server.Handle(Req("GET", "/api/snapshot", auth: token + "x")).Status);

            var snap = server.Handle(Req("GET", "/api/snapshot", auth: token));
            Assert.StartsWith("200", snap.Status);
            using (var doc = JsonDocument.Parse(snap.Body))
                Assert.Equal("main", doc.RootElement.GetProperty("page").GetString());

            var before = RemotePressAction.Downs;
            Assert.StartsWith("200", server.Handle(Req("POST", "/api/input", """{"control":"key","index":0,"kind":"press"}""", token)).Status);
            await WaitFor(() => RemotePressAction.Downs > before);

            foreach (var kind in new[] { "down", "up" }) // so that double and long presses work from the phone
                Assert.StartsWith("200", server.Handle(Req("POST", "/api/input", $$"""{"control":"key","index":0,"kind":"{{kind}}"}""", token)).Status);
            Assert.StartsWith("400", server.Handle(Req("POST", "/api/input", "{oops", token)).Status);
            Assert.StartsWith("200", server.Handle(Req("POST", "/api/page", """{"name":"two"}""", token)).Status);
            await WaitFor(() => sp.GetRequiredService<DeckRuntime>().Snapshot(-1).Page == "two");
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Fact]
    public async Task Remote_drops_silent_clients_and_still_answers_others()
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        var profilePath = Path.Combine(_root, "profile.json");
        File.WriteAllText(profilePath, $$"""{ "remote": { "enabled": true, "port": {{port}} }, "pages": { "main": { "keys": [] } } }""");
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDeckRuntime(new DeckPaths(profilePath, Path.Combine(_root, "data")), new FakeDeviceSource(DeviceModels.Find(0x0300, 0x1003)!));
        using var host = builder.Build();
        await host.StartAsync();
        var sp = host.Services;
        using var server = new RemoteServer(sp.GetRequiredService<DeckRuntime>(), sp.GetRequiredService<ProfileStore>(),
            sp.GetRequiredService<DeckPaths>(), NullLogger<RemoteServer>.Instance) { RequestTimeout = TimeSpan.FromSeconds(1) };
        await server.StartAsync(CancellationToken.None);
        var silent = new List<System.Net.Sockets.TcpClient>();
        try
        {
            await WaitFor(() => // the server starts listening in the background
            {
                try { using var c = new System.Net.Sockets.TcpClient(); c.Connect(IPAddress.Loopback, port); return true; }
                catch (System.Net.Sockets.SocketException) { return false; }
            });
            for (var i = 0; i < 40; i++) // more than the server keeps open
            {
                var c = new System.Net.Sockets.TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, port);
                silent.Add(c);
            }
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Assert.Equal(0, await silent[0].GetStream().ReadAsync(new byte[1], limit.Token)); // closed by the server

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var ok = false;
            for (var i = 0; i < 50 && !ok; i++)
            {
                try { ok = (await http.GetAsync($"http://127.0.0.1:{port}/?a=1&a=2")).IsSuccessStatusCode; }
                catch (HttpRequestException) { await Task.Delay(100); }
            }
            Assert.True(ok);
        }
        finally
        {
            silent.ForEach(c => c.Dispose());
            await server.StopAsync(CancellationToken.None);
            await host.StopAsync();
        }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(50);
        Assert.True(condition());
    }
}
