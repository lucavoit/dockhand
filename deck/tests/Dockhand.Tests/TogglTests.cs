using System.Net;
using System.Text;
using Dockhand.Actions.Toggl;
using Dockhand.Core.Rendering;
using Dockhand.Core.Security;
using SkiaSharp;

namespace Dockhand.Tests;

public sealed class TogglTests
{
    private sealed class Secrets : ISecretStore
    {
        public string? Get(string name) => "token";
        public void Set(string name, string value) { }
        public void Delete(string name) { }
    }

    /// <summary>Answers Toggl API calls from a script and records them.</summary>
    private sealed class FakeToggl : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        public Func<HttpRequestMessage, string> Answer { get; set; } = _ => "null";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer(request), Encoding.UTF8, "application/json") });
        }
    }

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly TogglProject Docs = new(1, 9, "Docs", "#06aaf5", true);
    private static readonly TogglProject Dockhand = new(2, 9, "Dockhand", "#f59e0b", true);
    private static readonly TogglProject Old = new(3, 9, "Old", "#999999", false);

    private static (TogglService, FakeToggl) Create()
    {
        var fake = new FakeToggl();
        var service = new TogglService(new TogglApi(new HttpClient(fake), new Secrets()));
        service.SetProjects([Docs, Dockhand, Old]);
        return (service, fake);
    }

    private static TogglEntry Entry(long id, long project, TimeSpan ago, TimeSpan? length, string? text = null) =>
        new(id, 9, project, text, Now - ago, length is { } l ? (long)l.TotalSeconds : -(Now - ago).ToUnixTimeSeconds());

    [Fact]
    public void Today_gives_the_running_timer_total_and_recent_projects_first()
    {
        var (toggl, _) = Create();
        toggl.Apply([
            Entry(3, Dockhand.Id, TimeSpan.FromMinutes(20), null, "Toggl timer key"),
            Entry(2, Docs.Id, TimeSpan.FromHours(2), TimeSpan.FromMinutes(90)),
        ]);
        Assert.Equal(3, toggl.Running!.Id);
        Assert.Equal(2, toggl.Last!.Id);
        var today = toggl.Today(Now);
        Assert.InRange(today.TotalMinutes, 109.9, 110.1);
        Assert.Equal(["Dockhand", "Docs"], toggl.RecentProjects.Select(p => p.Name)); // inactive "Old" left out
    }

    [Fact]
    public async Task Press_stops_then_resumes_the_last_entry()
    {
        var (toggl, fake) = Create();
        var running = Entry(5, Docs.Id, TimeSpan.FromMinutes(10), null, "Writing");
        toggl.Apply([running]);
        string Json(TogglEntry e) => System.Text.Json.JsonSerializer.Serialize(e);

        fake.Answer = r => r.RequestUri!.AbsolutePath.EndsWith("/current") ? Json(running) : "{}";
        await toggl.PressAsync();
        Assert.Null(toggl.Running);
        Assert.Equal(5, toggl.Last!.Id);
        Assert.Equal(["GET /api/v9/me/time_entries/current", "PATCH /api/v9/workspaces/9/time_entries/5/stop"], fake.Calls);

        fake.Calls.Clear();
        var resumed = running with { Id = 6, Start = DateTimeOffset.UtcNow };
        fake.Answer = r => r.Method == HttpMethod.Post ? Json(resumed) : "null";
        await toggl.PressAsync();
        Assert.Equal(6, toggl.Running!.Id);
        Assert.Equal(["GET /api/v9/me/time_entries/current", "POST /api/v9/workspaces/9/time_entries"], fake.Calls);
    }

    [Fact]
    public async Task Knob_pick_starts_the_picked_project()
    {
        var (toggl, fake) = Create();
        toggl.Apply([Entry(5, Docs.Id, TimeSpan.FromMinutes(10), null)]);
        toggl.MovePick(1);
        Assert.Equal("Dockhand", toggl.Picked!.Name);
        fake.Answer = r => r.Method == HttpMethod.Post ? System.Text.Json.JsonSerializer.Serialize(Entry(7, Dockhand.Id, TimeSpan.Zero, null)) : "null";
        await toggl.PressAsync();
        Assert.Null(toggl.Picked);
        Assert.Equal(Dockhand.Id, toggl.Running!.ProjectId);
    }

    [Fact]
    public void Sync_interval_is_a_clamped_setting()
    {
        var (toggl, _) = Create();
        Assert.Equal(TogglService.DefaultSyncMinutes, toggl.SyncMinutes);
        toggl.SetSyncMinutes(10);
        Assert.Equal(10, toggl.SyncMinutes);
        toggl.SetSyncMinutes(-3);
        Assert.Equal(0, toggl.SyncMinutes);
        toggl.SetSyncMinutes(999);
        Assert.Equal(120, toggl.SyncMinutes);
    }

    [Fact]
    public void Timer_key_preview()
    {
        var output = Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS");
        if (string.IsNullOrEmpty(output))
            return;
        var states = new List<Action<TogglService>>
        {
            t => t.Apply([Entry(3, Dockhand.Id, TimeSpan.FromMinutes(47) + TimeSpan.FromSeconds(12), null, "Toggl timer key"), Entry(2, Docs.Id, TimeSpan.FromHours(3), TimeSpan.FromMinutes(95))]),
            t => t.Apply([Entry(2, Docs.Id, TimeSpan.FromHours(3), TimeSpan.FromMinutes(95))]),
            t => { t.Apply([Entry(3, Dockhand.Id, TimeSpan.FromMinutes(5), null)]); t.MovePick(1); },
        };
        const int cell = 144, gap = 16;
        foreach (var preset in new[] { KeyStyle.Modern, KeyStyle.Glass, KeyStyle.Cartoon })
        {
            using var surface = SKSurface.Create(new SKImageInfo(states.Count * (cell + gap) + gap, cell + 2 * gap));
            surface.Canvas.Clear(new SKColor(0x0A, 0x0D, 0x14));
            for (var i = 0; i < states.Count; i++)
            {
                var (toggl, _) = Create();
                states[i](toggl);
                var key = new TogglTimerAction(toggl);
                using var image = SKImage.FromEncodedData(KeyRenderer.RenderPreviewPng(key.Render, style: new KeyStyle { Preset = preset }));
                var x = gap + i * (cell + gap);
                surface.Canvas.Save();
                surface.Canvas.ClipRoundRect(new SKRoundRect(new SKRect(x, gap, x + cell, gap + cell), 14), antialias: true);
                surface.Canvas.DrawImage(image, x, gap);
                surface.Canvas.Restore();
            }
            using var png = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(output, $"toggl-timer-{preset}.png"), png.ToArray());
        }
    }
}
