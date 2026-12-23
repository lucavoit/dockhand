using System.ComponentModel;
using System.Text.Json.Serialization;
using Dockhand.Core.Actions;
using SkiaSharp;

namespace Dockhand.Core.Configuration;

/// <summary>
/// What a group of keys shows and how. Kept apart from the position so the editor can build its form from
/// this class alone (see <see cref="SettingsSchema"/>).
/// </summary>
public class GroupOptions
{
    public const string ClockKind = "clock", StatsKind = "stats", MediaKind = "media", TextKind = "text", ImageKind = "image", AppKind = "app";

    [Description("What the keys show together. Their presses stay as they are. App: what the connected app's action on the first key shows (title, value, progress).")]
    [Choices(ClockKind, StatsKind, MediaKind, TextKind, ImageKind, AppKind)]
    public string Show { get; set; } = ClockKind;

    [Description("A layout made for the size of the group. Empty: the first one that fits. Layouts that don't fit the group are ignored.")]
    [Choices(GroupLayouts.Time, GroupLayouts.Digits, GroupLayouts.Side, GroupLayouts.Cover, GroupLayouts.Ring, GroupLayouts.Bar, GroupLayouts.Panel)]
    public string? Layout { get; set; }

    [Description("For Text: the words to show. They are spread over the keys, so no word is cut.")]
    public string? Text { get; set; }

    [Description("For Image: a picture or an icon, drawn across all keys.")]
    [Icon]
    public string? Image { get; set; }

    [Description("The space between two keys, as the picture sees it (0–40). The real gap hides this much of it, so shapes carry on across keys.")]
    public int Gap { get; set; } = GroupLayouts.DefaultGap;

    [Description("What each key says about its action, on top of the picture. Off keeps the picture clean.")]
    [Choices(GroupLayouts.Off, GroupLayouts.IconOnly, GroupLayouts.TextOnly, GroupLayouts.Both)]
    public string Indicator { get; set; } = GroupLayouts.Off;

    [Description("Draw the indicator without the dark pill behind it.")]
    public bool Plain { get; set; }
}

/// <summary>
/// Several neighbouring display keys that show one picture together, a rectangle in the key grid. Each key
/// keeps its own action: a group only decides what the keys show.
/// </summary>
public sealed class KeyGroup : GroupOptions
{
    /// <summary>The key at the top left, counted from 0 within its row.</summary>
    public int Column { get; set; }
    public int Row { get; set; }
    public int Columns { get; set; } = 2;
    public int Rows { get; set; } = 1;

    [JsonIgnore]
    public int Count => Columns * Rows;

    /// <summary>The index of the key in the cell (<paramref name="column"/>, <paramref name="row"/>) of the group, on a deck with <paramref name="deckColumns"/> columns.</summary>
    public int KeyAt(int column, int row, int deckColumns) => (Row + row) * deckColumns + Column + column;

    /// <summary>The cell of a key, or null if the key is not in the group.</summary>
    public (int Column, int Row)? CellOf(int key, int deckColumns)
    {
        var (c, r) = (key % deckColumns - Column, key / deckColumns - Row);
        return c >= 0 && c < Columns && r >= 0 && r < Rows ? (c, r) : null;
    }

    public IEnumerable<int> Keys(int deckColumns)
    {
        for (var r = 0; r < Rows; r++)
            for (var c = 0; c < Columns; c++)
                yield return KeyAt(c, r, deckColumns);
    }

    /// <summary>True if the two groups share a key.</summary>
    public bool Overlaps(KeyGroup other) =>
        Column < other.Column + other.Columns && other.Column < Column + Columns && Row < other.Row + other.Rows && other.Row < Row + Rows;

    public void CopyOptions(GroupOptions from)
    {
        Show = from.Show;
        Layout = string.IsNullOrWhiteSpace(from.Layout) ? null : from.Layout;
        Text = string.IsNullOrWhiteSpace(from.Text) ? null : from.Text;
        Image = string.IsNullOrWhiteSpace(from.Image) ? null : from.Image;
        Gap = Math.Clamp(from.Gap, 0, 40);
        Indicator = from.Indicator;
        Plain = from.Plain;
    }

    /// <summary>Equal for groups that look the same; the runtime redraws when it changes.</summary>
    public string Fingerprint => $"{Column},{Row},{Columns},{Rows}|{Show}|{Layout}|{Text}|{Image}|{Gap}|{Indicator}|{Plain}";
}

/// <summary>A reading for a group of keys that shows PC stats.</summary>
public sealed record GroupMetric(string Label, double Value, string Unit, double Max = 100);

/// <summary>The song a group of keys shows.</summary>
/// <summary>What a connected app's action shows right now, for a group of kind "app".</summary>
public sealed record GroupAppFace(string Title, string? Value, double? Progress, string? Icon, string? Color, string? Badge);

public sealed record GroupTrack(string Title, string Artist, SKImage? Cover, bool Playing, TimeSpan Position, TimeSpan Length);

/// <summary>
/// Live data for groups, provided by the actions assembly (PC stats, the song that plays) so that the
/// drawing code stays free of Windows specifics. May be missing, e.g. in tests: groups then show a placeholder.
/// </summary>
public interface IGroupData
{
    /// <summary>Called when a page with a group of this kind appears, so that services behind it can start.</summary>
    void Prepare(string show);

    /// <summary>CPU, RAM, GPU, disk, temperature and network, in this order; entries without a reading are left out.</summary>
    IReadOnlyList<GroupMetric> Metrics();

    GroupTrack? Track();
}

/// <summary>The built-in layouts and which group shapes they are made for.</summary>
public static class GroupLayouts
{
    public const string Time = "time", Digits = "digits", Side = "side", Cover = "cover", Ring = "ring", Bar = "bar", Panel = "panel";
    public const string Off = "off", IconOnly = "icon", TextOnly = "text", Both = "both";
    public const int DefaultGap = 14;

    public sealed record Layout(string Id, string Show, string Label, Func<int, int, bool> Fits);

    public static readonly IReadOnlyList<Layout> All =
    [
        new(Time, GroupOptions.ClockKind, "Time and date", (_, _) => true),
        new(Digits, GroupOptions.ClockKind, "One digit per key", (c, r) => c == 2 && r == 2),
        new(Side, GroupOptions.MediaKind, "Cover and title", (c, r) => r == 1 && c >= 2),
        new(Cover, GroupOptions.MediaKind, "Full cover, text on the bottom keys", (_, _) => true),
        new(Ring, GroupOptions.StatsKind, "A ring per key", (_, _) => true),
        new(Bar, GroupOptions.StatsKind, "A bar per key", (_, _) => true),
        new(Panel, GroupOptions.AppKind, "Icon, title, value and progress", (_, _) => true),
    ];

    /// <summary>The layouts made for this kind and size.</summary>
    public static IEnumerable<Layout> For(string show, int columns, int rows) =>
        All.Where(l => l.Show == show && l.Fits(columns, rows));

    /// <summary>The chosen layout if it fits, else the first one that does; null for kinds without layouts.</summary>
    public static string? Resolve(string show, string? wanted, int columns, int rows)
    {
        var fitting = For(show, columns, rows).ToList();
        return fitting.Find(l => l.Id == wanted)?.Id ?? fitting.FirstOrDefault()?.Id;
    }
}
