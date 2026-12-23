using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Threading;
using Dockhand.Core;
using Dockhand.Core.Configuration;
using Dockhand.Editor;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Tests;

public sealed class GroupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "deck-groups-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private EditorSession Session(string profile)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, profile);
        return new EditorSession(new DeckPaths(path, Path.Combine(_dir, "data")), client: new Dockhand.Core.Remote.DeckClient("dockhand-test-" + Guid.NewGuid().ToString("N")));
    }

    private sealed class FakeData : IGroupData
    {
        public void Prepare(string show) { }

        public IReadOnlyList<GroupMetric> Metrics() =>
        [
            new("CPU", 42, "%"), new("RAM", 68, "%"), new("GPU", 17, "%"), new("Disk C", 100, "%"), new("Temp", 61, "°"), new("Down MB/s", 12.5, "MB/s", 12),
        ];

        public GroupTrack? Track() => new("A very long song title that needs several lines to fit", "An artist with a rather long name",
            null, true, TimeSpan.FromSeconds(72), TimeSpan.FromSeconds(161));
    }

    public static IEnumerable<object[]> Shapes() =>
        from shape in new[] { (1, 1), (2, 1), (3, 1), (1, 2), (2, 2), (3, 2) }
        select new object[] { shape.Item1, shape.Item2 };

    [Fact]
    public void Group_cells_and_overlaps()
    {
        var group = new KeyGroup { Column = 1, Row = 0, Columns = 2, Rows = 2 };
        Assert.Equal([1, 2, 4, 5], group.Keys(3));
        Assert.Equal((1, 1), group.CellOf(5, 3));
        Assert.Null(group.CellOf(0, 3));
        Assert.True(group.Overlaps(new KeyGroup { Column = 2, Row = 1, Columns = 1, Rows = 1 }));
        Assert.False(group.Overlaps(new KeyGroup { Column = 0, Row = 0, Columns = 1, Rows = 2 }));
    }

    [Fact]
    public void Layouts_only_offer_what_fits_the_shape()
    {
        Assert.Equal([GroupLayouts.Time], GroupLayouts.For("clock", 3, 1).Select(l => l.Id));
        Assert.Equal([GroupLayouts.Time, GroupLayouts.Digits], GroupLayouts.For("clock", 2, 2).Select(l => l.Id));
        Assert.Equal(GroupLayouts.Time, GroupLayouts.Resolve("clock", GroupLayouts.Digits, 3, 2)); // doesn't fit 3 × 2: falls back
        Assert.Equal(GroupLayouts.Cover, GroupLayouts.Resolve("media", GroupLayouts.Side, 2, 2));
        Assert.Null(GroupLayouts.Resolve("text", null, 3, 2));
    }

    [Fact]
    public void Words_are_handed_to_keys_without_cutting_one()
    {
        Assert.Equal(["Focus", "time."], GroupPainter.Chunks(["Focus", "time."], 6).Select(chunk => string.Concat(chunk)));
        var chunks = GroupPainter.Chunks(["a", "b", "c", "d", "e"], 3);
        Assert.Equal(["a b", "c d", "e"], chunks.Select(chunk => string.Join(" ", chunk)));
        Assert.Empty(GroupPainter.Chunks([], 3));
    }

    [Fact]
    public void Profile_keeps_groups_and_indicators()
    {
        var json = """
            { "pages": { "main": { "groups": [ { "column": 0, "row": 0, "columns": 3, "rows": 1, "show": "clock", "indicator": "icon" } ],
              "keys": [ { "action": "audio.mute", "indicator": "text" } ] } } }
            """;
        var profile = ProfileJson.Parse(json);
        var page = profile.Pages["main"];
        var (group, column, row) = page.GroupOf(2, 3)!.Value;
        Assert.Equal((2, 0), (column, row));
        Assert.Equal("icon", group.Indicator);
        Assert.Equal("text", page.Keys[0]!.Indicator);
        Assert.Null(page.GroupOf(3, 3));
        var again = ProfileJson.Parse(System.Text.Json.JsonSerializer.Serialize(profile, ProfileJson.Options));
        Assert.Equal(group.Fingerprint, again.Pages["main"].Groups![0].Fingerprint);
    }

    /// <summary>The promise of the layouts: whatever is drawn on a key stays away from its edge, so a gap can never cut it.</summary>
    [Theory]
    [MemberData(nameof(Shapes))]
    public void Nothing_but_the_picture_touches_the_edge_of_a_key(int columns, int rows)
    {
        var words = "Supercalifragilisticexpialidocious Focus time Phone away today";
        foreach (var show in new[] { "clock", "stats", "media", "text", "app" })
        {
            foreach (var layout in new string?[] { null }.Concat(GroupLayouts.For(show, columns, rows).Select(l => l.Id)))
            {
                var group = new KeyGroup { Columns = columns, Rows = rows, Show = show, Layout = layout, Text = words, Indicator = GroupLayouts.Both };
                var frame = GroupFrame.Take(group, new FakeData(), new DateTime(2026, 12, 23, 14, 32, 0),
                    new GroupAppFace("Build queue with a rather long name", "12 minutes left", 0.6, "timer", "#22d3ee", "3"));
                var indicator = new GroupIndicator(GroupLayouts.Both, "Start Toggl timer with a long name", "timer", Plain: false);
                for (var row = 0; row < rows; row++)
                {
                    for (var column = 0; column < columns; column++)
                    {
                        var png = KeyRenderer.RenderPreviewPng(c => GroupPainter.Draw(c, group, column, row, frame, indicator, background: false));
                        using var bitmap = SKBitmap.Decode(png);
                        for (var y = 0; y < bitmap.Height; y++)
                        {
                            for (var x = 0; x < bitmap.Width; x++)
                            {
                                const int edge = 6;
                                if (x >= edge && x < bitmap.Width - edge && y >= edge && y < bitmap.Height - edge)
                                    continue;
                                var pixel = bitmap.GetPixel(x, y);
                                Assert.True(pixel.Red < 24 && pixel.Green < 24 && pixel.Blue < 24,
                                    $"{show}/{layout} {columns}x{rows} key {column},{row}: content reaches the edge at {x},{y}");
                            }
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void Groups_draw_for_every_kind_and_gap()
    {
        foreach (var show in new[] { "clock", "stats", "media", "text", "image", "app" })
        {
            foreach (var gap in new[] { 0, 14, 40 })
            {
                var group = new KeyGroup { Columns = 3, Rows = 2, Show = show, Gap = gap, Text = "Hello" };
                var app = new GroupAppFace("Build", "12", 0.5, null, null, null);
                var frame = GroupFrame.Take(group, new FakeData(), DateTime.Now, app);
                Assert.NotEmpty(GroupPainter.Preview(group, 1, 1, new FakeData(), null, null, app));
                Assert.False(string.IsNullOrEmpty(frame.Stamp(group)));
            }
        }
    }

    [Fact]
    public async Task A_gif_in_a_group_moves()
    {
        const string twoFrameGif = "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQACgAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBFAABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "two.gif");
        File.WriteAllBytes(path, Convert.FromBase64String(twoFrameGif));
        var group = new KeyGroup { Columns = 2, Rows = 1, Show = "image", Image = path };
        var stamps = new HashSet<string>();
        for (var i = 0; i < 30; i++)
        {
            stamps.Add(GroupFrame.Take(group, null, DateTime.Now).Stamp(group));
            await Task.Delay(20);
        }
        Assert.True(stamps.Count >= 2, "the stamp changes with the frame, so the deck draws the group again");
    }

    [Fact]
    public void Stamp_changes_with_the_minute_and_the_song_not_with_seconds()
    {
        var group = new KeyGroup { Columns = 2, Rows = 1, Show = "clock" };
        string Stamp(DateTime at) => GroupFrame.Take(group, null, at).Stamp(group);
        Assert.Equal(Stamp(new DateTime(2026, 1, 1, 9, 5, 1)), Stamp(new DateTime(2026, 1, 1, 9, 5, 58)));
        Assert.NotEqual(Stamp(new DateTime(2026, 1, 1, 9, 5, 1)), Stamp(new DateTime(2026, 1, 1, 9, 6, 0)));
    }

    /// <summary>Writes the layouts as one image when DOCKHAND_SCREENSHOTS is set.</summary>
    [Fact]
    public void Group_gallery()
    {
        var output = Environment.GetEnvironmentVariable("DOCKHAND_SCREENSHOTS");
        if (string.IsNullOrEmpty(output))
            return;
        var cases = new (string Show, string? Layout, int Columns, int Rows, string Indicator)[]
        {
            ("clock", null, 3, 2, "off"), ("clock", "digits", 2, 2, "off"), ("stats", "ring", 3, 2, "off"),
            ("stats", "bar", 3, 1, "off"), ("media", "cover", 3, 2, "off"), ("media", "side", 3, 1, "off"),
            ("text", null, 3, 2, "off"), ("stats", "ring", 3, 2, "both"), ("app", null, 3, 2, "off"),
        };
        const int cell = 144, gap = 14, margin = 24;
        const int perRow = 3;
        var width = perRow * (3 * (cell + gap) + margin) + margin;
        var height = ((cases.Length + perRow - 1) / perRow) * (2 * (cell + gap) + margin) + margin;
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(new SKColor(0x05, 0x07, 0x0B));
        for (var i = 0; i < cases.Length; i++)
        {
            var (show, layout, columns, rows, indicator) = cases[i];
            var group = new KeyGroup { Show = show, Layout = layout, Columns = columns, Rows = rows, Text = "Focus time. Phone away.", Indicator = indicator };
            var mark = new GroupIndicator(indicator, "Mute mic", "mic", false);
            var originX = margin + i % perRow * (3 * (cell + gap) + margin);
            var originY = margin + i / perRow * (2 * (cell + gap) + margin);
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < columns; c++)
                {
                    using var key = SKImage.FromEncodedData(GroupPainter.Preview(group, c, r, new FakeData(), mark, null, new GroupAppFace("Build queue", "12 min", 0.6, "timer", "#22d3ee", null)));
                    var x = originX + c * (cell + gap);
                    var y = originY + r * (cell + gap);
                    surface.Canvas.Save();
                    surface.Canvas.ClipRoundRect(new SKRoundRect(new SKRect(x, y, x + cell, y + cell), 14), antialias: true);
                    surface.Canvas.DrawImage(key, x, y);
                    surface.Canvas.Restore();
                }
            }
        }
        using var png = surface.Snapshot().Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(output, "groups.png"), png.ToArray());
    }

    [Fact]
    public void Editor_makes_edits_and_removes_groups_and_keeps_actions()
    {
        using var session = Session("""{ "pages": { "main": { "keys": [ { "action": "audio.mute" }, { "action": "media.key" }, null, null, null, null ] } } }""");
        Assert.True(session.CanGroup(0, 3, 2));
        Assert.False(session.CanGroup(1, 3, 1)); // runs off the deck
        session.CreateGroup(0, 2, 1);
        Assert.False(session.CanGroup(1, 2, 1)); // takes a key of the group
        Assert.True(session.CanGroup(2, 1, 2));
        var group = session.GroupOf(1)!;
        Assert.Same(group, session.GroupOf(0));

        session.SetGroupOptions(group, JsonSerializer.SerializeToElement(new GroupOptions { Show = "stats", Layout = "bar", Gap = 99, Indicator = "icon" }, ProfileJson.Options));
        Assert.Equal(("stats", "bar", 40, "icon"), (group.Show, group.Layout, group.Gap, group.Indicator));
        session.SetIndicator(Dockhand.Device.Control.Key(1), "text");
        Assert.Equal("text", session.Document.Profile.Pages["main"].Keys[1]!.Indicator);
        Assert.NotEmpty(session.KeyImage(0));
        Assert.NotEmpty(session.KeyImage(1));

        session.Document.Save();
        var again = ProfileJson.Parse(File.ReadAllText(session.Document.Path));
        Assert.Equal("stats", again.Pages["main"].Groups![0].Show);
        Assert.Equal("audio.mute", again.Pages["main"].Keys[0]!.Action);

        session.RemoveGroup(group);
        Assert.Null(session.GroupOf(0));
        Assert.Null(session.Document.Profile.Pages["main"].Groups);
        Assert.Equal("media.key", session.Document.Profile.Pages["main"].Keys[1]!.Action);
    }

    [Fact]
    public async Task Inspector_offers_grouping_and_shows_the_groups_settings()
    {
        await HeadlessApp.Session.Dispatch(async () =>
        {
            using var session = Session("""{ "pages": { "main": { "keys": [ { "action": "audio.mute" }, null, null, null, null, null ] } } }""");
            var window = new MainWindow(session) { Width = 1180, Height = 900 };
            window.Show();
            session.Select(Dockhand.Device.Control.Key(0));
            for (var i = 0; i < 5; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(15);
            }
            session.CreateGroup(0, 2, 2);
            for (var i = 0; i < 5; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(15);
            }
            var texts = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains(texts, t => t is not null && t.StartsWith("GROUP OF 4 KEYS"));
            session.RemoveGroup(session.GroupOf(0)!);
            Dispatcher.UIThread.RunJobs();
            window.Close();
            return true;
        }, CancellationToken.None);
    }
}
