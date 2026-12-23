#pragma warning disable CS0618 // Bitmap.Save(string): the simple overload is enough for test screenshots
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Dockhand.Actions.Toggl;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Security;
using Dockhand.Editor;
using Microsoft.Extensions.DependencyInjection;
using Control = Dockhand.Device.Control;

namespace Dockhand.Tests;

/// <summary>The project dropdown of the "Toggl project" key.</summary>
public sealed class TogglPickerTests : IDisposable
{
    private const string Projects = """
        [{"id":12,"workspace_id":9,"name":"Website","color":"#2da608","active":true},
         {"id":11,"workspace_id":9,"name":"Admin","color":"#06aaf5","active":true},
         {"id":13,"workspace_id":9,"name":"Archived","color":"#999999","active":false}]
        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("deck-toggl-").FullName;

    /// <summary>Knows one token, "good", and counts requests.</summary>
    private sealed class FakeToggl : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public HttpStatusCode? Fail { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var token = Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!));
            var status = Fail ?? (token == "good:api_token" ? HttpStatusCode.OK : HttpStatusCode.Forbidden);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(Projects, Encoding.UTF8, "application/json") });
        }
    }

    private static (TogglProjectOptions, FakeToggl, MemorySecretStore) Create(string? token)
    {
        var (fake, secrets) = (new FakeToggl(), new MemorySecretStore());
        if (token is not null)
            secrets.Set(TogglApi.SecretName, token);
        return (new TogglProjectOptions(new TogglApi(new HttpClient(fake), secrets), secrets), fake, secrets);
    }

    [Fact]
    public async Task Lists_active_projects_with_one_request()
    {
        var (options, fake, _) = Create("good");
        var list = await options.LoadAsync();
        Assert.Equal(["Admin", "Website"], list.Select(o => o.Name));
        await options.LoadAsync();
        Assert.Equal(1, fake.Calls);
        await options.LoadAsync(refresh: true);
        Assert.Equal(2, fake.Calls);
    }

    [Fact]
    public async Task A_failed_load_is_not_repeated_until_reload()
    {
        var (options, fake, _) = Create("good");
        fake.Fail = HttpStatusCode.PaymentRequired;
        await Assert.ThrowsAsync<InvalidOperationException>(() => options.LoadAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => options.LoadAsync());
        Assert.Equal(1, fake.Calls);
        fake.Fail = null;
        Assert.Equal(2, (await options.LoadAsync(refresh: true)).Count);
    }

    [Fact]
    public async Task A_wrong_token_is_not_kept()
    {
        var (options, fake, secrets) = Create(null);
        Assert.Empty(await options.LoadAsync());
        Assert.Equal(0, fake.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => options.ConnectAsync("bad"));
        Assert.False(options.Connected);

        await options.ConnectAsync(" good ");
        Assert.Equal("good", secrets.Get(TogglApi.SecretName));
        await Assert.ThrowsAsync<InvalidOperationException>(() => options.ConnectAsync("bad"));
        Assert.Equal("good", secrets.Get(TogglApi.SecretName));
        Assert.Equal(2, (await options.LoadAsync()).Count);
    }

    [Fact]
    public async Task Picking_a_project_in_the_editor_fills_in_the_key()
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, """
            { "startPage": "main", "pages": { "main": { "keys": [
              { "action": "toggl.switch", "settings": { "projectId": 99, "workspaceId": 9, "projectName": "Finished", "projectColor": "#525266", "label": "Mine" } } ] } } }
            """);
        await HeadlessApp.Session.Dispatch(async () =>
        {
            var fake = new FakeToggl();
            var secrets = new MemorySecretStore();
            var catalog = new ActionCatalogView(s => s.AddHttpClient<TogglApi>().ConfigurePrimaryHttpMessageHandler(() => fake), secrets);
            using var session = new EditorSession(new DeckPaths(path, Path.Combine(_dir, "data")), catalog,
                new Dockhand.Core.Remote.DeckClient("dockhand-test-" + Guid.NewGuid().ToString("N")));
            var window = new MainWindow(session) { Width = 1180, Height = 960 };
            window.Show();

            async Task Settle()
            {
                for (var i = 0; i < 10; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(20);
                }
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            ComboBox Picker() => window.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.ItemsSource is IEnumerable<SettingOption>);
            List<SettingOption> Items() => [.. (IEnumerable<SettingOption>)Picker().ItemsSource!];
            JsonElement Settings() => session.SlotOf(Control.Key(0))!.Settings!.Value;
            void Shot(string name)
            {
                if (Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS") is { Length: > 0 } output)
                    window.CaptureRenderedFrame()!.Save(Path.Combine(output, name));
            }

            // Not connected: the saved project still shows, and there is a place for the token.
            session.Select(Control.Key(0));
            await Settle();
            Assert.Equal(["Stop only (no project)", "Finished"], Items().Select(o => o.Name));
            Assert.Equal("Finished", ((SettingOption)Picker().SelectedItem!).Name);
            Shot("editor-toggl-connect.png");
            Assert.False(session.Document.Dirty);

            secrets.Set(TogglApi.SecretName, "good");
            session.Select(Control.Key(1));
            await Settle();
            session.Select(Control.Key(0));
            await Settle();
            Assert.Equal(["Stop only (no project)", "Finished", "Admin", "Website"], Items().Select(o => o.Name));
            Assert.False(session.Document.Dirty, "loading the list must not change the profile");

            Picker().SelectedItem = Items().Single(o => o.Name == "Website");
            await Settle();
            Assert.Equal(12, Settings().GetProperty("projectId").GetInt64());
            Assert.Equal("Website", Settings().GetProperty("projectName").GetString());
            Assert.Equal("#2da608", Settings().GetProperty("projectColor").GetString());
            Assert.Equal("Mine", Settings().GetProperty("label").GetString());
            Assert.Contains(window.GetLogicalDescendants().OfType<TextBox>(), t => t.Text == "#2da608");
            Shot("editor-toggl.png");

            Picker().SelectedItem = Items()[0];
            await Settle();
            Assert.False(Settings().TryGetProperty("projectId", out _));
            Assert.False(Settings().TryGetProperty("projectColor", out _));

            session.Undo();
            session.Undo();
            await Settle();
            Assert.Equal("Finished", ((SettingOption)Picker().SelectedItem!).Name);
            Assert.Equal(1, fake.Calls);
            window.Close();
            return true; // makes this Dispatch<T>, which waits for the async body
        }, CancellationToken.None);
    }

    public void Dispose()
    {
        // a render may still be writing its cached frame when the test ends
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
