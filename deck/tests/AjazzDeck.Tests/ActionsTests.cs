using System.Text.Json;
using AjazzDeck.Actions.AiUsage;
using AjazzDeck.Actions.Desktop;
using AjazzDeck.Core.Configuration;
using AjazzDeck.Core.Rendering;
using AjazzDeck.Core.Security;
using AjazzDeck.Device;

namespace AjazzDeck.Tests;

public class ActionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deck-act-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("Ctrl+Shift+M", new ushort[] { 0x11, 0x10, 0x4D })]
    [InlineData("Win + D", new ushort[] { 0x5B, 0x44 })]
    [InlineData("F13", new ushort[] { 0x7C })]
    [InlineData("MediaPlayPause", new ushort[] { 0xB3 })]
    public void Chords_parse(string chord, ushort[] expected) => Assert.Equal(expected, WindowsInput.ParseChord(chord));

    [Fact]
    public void Unknown_key_names_are_rejected() => Assert.Throws<FormatException>(() => WindowsInput.ParseChord("Ctrl+Banana"));

    private static string Line(string ts, int input, int output, string id, string req = "r") =>
        JsonSerializer.Serialize(new
        {
            timestamp = ts,
            requestId = req,
            message = new { id, usage = new { input_tokens = input, output_tokens = output, cache_creation_input_tokens = 0, cache_read_input_tokens = 999999 } },
        });

    [Fact]
    public void Claude_usage_dedupes_streamed_messages_and_builds_five_hour_blocks()
    {
        var projects = Path.Combine(_dir, "projects", "some-project");
        Directory.CreateDirectory(projects);
        var now = new DateTimeOffset(2026, 12, 21, 15, 30, 0, TimeSpan.Zero);
        File.WriteAllLines(Path.Combine(projects, "a.jsonl"),
        [
            Line("2026-12-21T09:10:00Z", 100, 50, "m1"),
            Line("2026-12-21T09:10:01Z", 100, 50, "m1"),   // streamed duplicate
            Line("2026-12-21T14:20:00Z", 10, 5, "m2"),     // past the 09:00–14:00 window: new block from 14:00
            "not json",
            JsonSerializer.Serialize(new { type = "summary" }),
        ]);

        var usage = new ClaudeUsageReader([_dir], () => now).Read();

        Assert.Equal(15, usage.Block.Used);                       // active block 14:00–19:00
        Assert.Equal(150, usage.Block.AutoLimit);                 // previous peak block
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 19, 0, 0, TimeSpan.Zero), usage.Block.ResetsAt);
        Assert.Equal(165, usage.Week.Used);                       // cache reads excluded
    }

    [Fact]
    public void Missing_claude_data_is_an_explicit_error() =>
        Assert.Throws<InvalidOperationException>(() => new ClaudeUsageReader([_dir]).Read());

    [Fact]
    public void Copilot_quota_parses_the_editor_endpoint_shape()
    {
        var json = JsonDocument.Parse("""
            { "quota_reset_date": "2027-01-01", "quota_snapshots": { "premium_interactions": { "entitlement": 300, "remaining": 120.5, "unlimited": false } } }
            """).RootElement;
        var q = CopilotQuotaClient.ParseQuota(json)!;
        Assert.Equal(300, q.Limit);
        Assert.Equal(180, q.Used);
        Assert.False(q.Unlimited);
        Assert.NotNull(q.ResetsAt);
    }

    [Theory]
    [InlineData(999, "999")]
    [InlineData(1500, "1.5k")]
    [InlineData(25_000, "25k")]
    [InlineData(3_200_000, "3.2M")]
    public void Numbers_format_like_the_old_plugin(double value, string expected) =>
        Assert.Equal(expected, AiUsageAction.Fmt(value));

    [Fact]
    public void Example_profile_parses()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "profile.example.json");
        var profile = ProfileJson.Parse(File.ReadAllText(path));
        Assert.Equal("main", profile.FirstPage);
        Assert.Equal(6, profile.Pages["main"].Keys.Count);
        Assert.Equal("media.volume", profile.Pages["main"].Get(Control.Knob(0))!.Action);
    }

    [Fact]
    public void Every_ai_usage_style_renders()
    {
        var service = new AiUsageService(new ClaudeUsageReader([_dir]), new CopilotQuotaClient(new HttpClient(), new MemorySecretStore()));
        foreach (var style in new[] { "bar", "ring", "big", "battery", "segments" })
        {
            var action = new AiUsageAction(service);
            action.Settings.Style = style;
            var jpeg = KeyRenderer.Render(DeviceModels.All[^1], action.Render);
            Assert.True(jpeg.Length is > 100 and < 65535);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }
}
