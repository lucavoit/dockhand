using System.Text.Json;
using System.Text.Json.Serialization;
using Dockhand.Core.Rendering;
using Dockhand.Core.Rendering.Scenes;
using SkiaSharp;

namespace Dockhand.Core.Configuration;

/// <summary>
/// How the whole deck, or one page, looks: six colours by role, a font and a look. Nothing in it can run
/// anything, so a theme from someone else is safe to open.
/// </summary>
public sealed record DeckTheme
{
    public const string One = "one", Two = "two", Varied = "varied";

    /// <summary>A <see cref="KeyStyle"/> preset; null = modern.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Look { get; init; }

    /// <summary>A different look at night, only from profiles older than themes. Choosing a look in the editor ends it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NightLook { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Font { get; init; }

    /// <summary>Which colours icons take: "one" (the accent), "two" (both accents in turn) or "varied" (by what the key does); null = varied.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Icons { get; init; }

    public ThemeColors Day { get; init; } = new();

    /// <summary>null = the same colours all day.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThemeColors? Night { get; init; }

    /// <summary>
    /// Made from a profile older than themes: nothing on the deck may change by the update, so the screensaver
    /// stays as it was and colours aren't adjusted. Ends with the first change.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AsBefore { get; init; }

    /// <summary>The holiday whose moving picture is behind the keys. Only the built-in holiday themes have one; it isn't part of a theme file.</summary>
    [JsonIgnore]
    public string? Scene { get; init; }

    public ThemeColors ColorsAt(bool night) => night && Night is { } own ? own : Day;

    internal KeyStyle StyleAt(bool night)
    {
        var colors = ColorsAt(night);
        return new KeyStyle
        {
            Preset = night && NightLook is { } look ? look : Look, Font = Font, Background = colors.Background, TextColor = colors.Text,
            Adapt = !AsBefore || Night is not null,
            Roles = AsBefore ? null : new ThemeRoles(colors, Icons ?? Varied),
        };
    }

    /// <summary>Equal for equal themes.</summary>
    public static string KeyOf(DeckTheme? theme) => theme is null ? "" : JsonSerializer.Serialize(theme, ProfileJson.Options);
}

/// <summary>Six colours by role, each #rrggbb. An empty one leaves that part as each action draws it.</summary>
public sealed record ThemeColors
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Background { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Accent { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Accent2 { get; init; }

    /// <summary>For what is on: a running timer, an open mic.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Active { get; init; }

    /// <summary>For what needs a look soon. Red stays red in every theme.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Warning { get; init; }

    /// <summary>The roles in the order the editor shows them, with the colour an empty one stands for.</summary>
    internal static readonly (string Name, string Usual, Func<ThemeColors, string?> Get, Func<ThemeColors, string, ThemeColors> Set)[] Roles =
    [
        ("Background", "#1a1b20", c => c.Background, (c, v) => c with { Background = v }),
        ("Text", "#eef1f6", c => c.Text, (c, v) => c with { Text = v }),
        ("Accent", "#f59e0b", c => c.Accent, (c, v) => c with { Accent = v }),
        ("Accent 2", "#38bdf8", c => c.Accent2, (c, v) => c with { Accent2 = v }),
        ("Active", "#34d399", c => c.Active, (c, v) => c with { Active = v }),
        ("Warning", "#f59e0b", c => c.Warning, (c, v) => c with { Warning = v }),
    ];

    /// <summary>All six, with the usual colour in place of an empty one.</summary>
    internal SKColor[] Filled() => [.. Roles.Select(r => KeyCanvas.Color(r.Get(this) ?? r.Usual))];

    /// <summary>False if the text is hard to read on the background (WCAG's 4.5 to 1).</summary>
    internal bool Reads => Filled() is [var background, var text, ..] && Contrast.Between(text, background) >= 4.5;

    internal ThemeColors WithReadableText() => this with { Text = Hex(Contrast.Legible(Filled()[1], Filled()[0], 7)) };

    internal static string Hex(SKColor c) => $"#{c.Red:x2}{c.Green:x2}{c.Blue:x2}";

    /// <summary>A set in which everything can be told from the background.</summary>
    internal static ThemeColors Of(SKColor background, SKColor text, SKColor accent, SKColor accent2, SKColor active, SKColor warning,
        double textContrast = 7, double contrast = 3.4)
    {
        string On(SKColor c, double min) => Hex(Contrast.Legible(c, background, min));
        return new ThemeColors
        {
            Background = Hex(background), Text = On(text, textContrast), Accent = On(accent, contrast), Accent2 = On(accent2, contrast),
            Active = On(active, contrast), Warning = On(warning, contrast),
        };
    }

    /// <summary>The same colours for the night: on a dark background, brightened where needed.</summary>
    internal ThemeColors ForNight()
    {
        var c = Filled();
        var background = Contrast.Luminance(c[0]) > 0.2 ? KeyCanvas.Mix(c[0], SKColors.Black, 0.85f) : c[0];
        return Of(background, c[1], c[2], c[3], c[4], c[5], contrast: 4);
    }
}

/// <summary>Finds the theme in use and what it means for a key. The key's own style wins over the page's theme, and that over the deck's.</summary>
public static class Themes
{
    /// <summary>What a profile's own settings become, and what a new profile starts with.</summary>
    public const string Mine = "My deck";

    public const int MaxName = 24;

    private static ThemeColors C(string background, string text, string accent, string accent2, string active, string warning) =>
        new() { Background = background, Text = text, Accent = accent, Accent2 = accent2, Active = active, Warning = warning };

    /// <summary>These can't be changed: an edit in the editor makes a copy.</summary>
    public static readonly IReadOnlyList<(string Name, DeckTheme Theme)> BuiltIn =
    [
        ("Modern", new DeckTheme
        {
            Look = KeyStyle.Modern,
            Day = C("#f7f7f5", "#17191f", "#0b7a53", "#1d4ed8", "#0b7a53", "#c2410c"),
            Night = C("#1a1b20", "#ffffff", "#34d399", "#38bdf8", "#34d399", "#fb923c"),
        }),
        ("Glass", new DeckTheme
        {
            Look = KeyStyle.Glass,
            Day = C("#dfe7f7", "#1b2140", "#4f46e5", "#0284c7", "#0f8a63", "#c2410c"),
            Night = C("#0c2a35", "#eaf6f2", "#7fe0c3", "#8fd0ee", "#7fe0c3", "#f3c777"),
        }),
        ("Cartoon", new DeckTheme
        {
            Look = KeyStyle.Cartoon,
            Day = C("#bfe0f5", "#10294a", "#c81e3a", "#0b5cad", "#0b8f5a", "#d97706"),
            Night = C("#2a1210", "#ffe9d2", "#ffb35c", "#ff8a5c", "#ffd18a", "#ff8a5c"),
        }),
    ];

    /// <summary>More detailed than the others, and moving. Their colours belong to their picture, so they are the same day and night.</summary>
    public static readonly IReadOnlyList<(string Name, DeckTheme Theme)> Holidays =
    [
        (Holiday.Halloween, Scene(Holiday.Halloween, C("#2a1645", "#fff3df", "#ffa62b", "#b8ee5a", "#9ae04a", "#ffc34d"))),
        (Holiday.Christmas, Scene(Holiday.Christmas, C("#16305a", "#ffffff", "#ffd35c", "#a9e6ff", "#8be28f", "#ffb347"))),
        (Holiday.NewYear, Scene(Holiday.NewYear, C("#141c44", "#fff6df", "#ffd166", "#8ecbff", "#9df0c0", "#ffb347"))),
        (Holiday.Easter, Scene(Holiday.Easter, C("#bfe3ea", "#15382a", "#a02c5c", "#5a3f9e", "#1f7a43", "#b4500f"))),
    ];

    private static DeckTheme Scene(string name, ThemeColors colors) => new() { Look = KeyStyle.Modern, Day = colors, Scene = name };

    public static bool IsBuiltIn(string? name) => BuiltIn.Concat(Holidays).Any(b => Same(b.Name, name));

    internal static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Every theme to choose from, the built-in ones first.</summary>
    public static IEnumerable<(string Name, DeckTheme Theme)> All(Profile profile) =>
        BuiltIn.Concat(Holidays).Concat(profile.Themes.Where(t => t.Value is not null && !IsBuiltIn(t.Key)).Select(t => (t.Key, t.Value)));

    public static DeckTheme? Find(Profile profile, string? name) => All(profile).FirstOrDefault(t => Same(t.Name, name)).Theme;

    /// <summary>The name of the theme a page shows. An unknown one, e.g. from a hand-written profile, counts as none.</summary>
    /// <param name="holiday">A holiday that is on by date: it takes the place of the deck's theme.</param>
    public static string NameFor(Profile profile, string? page, string? holiday = null)
    {
        var own = page is null ? null : profile.Pages.GetValueOrDefault(page)?.Theme;
        return All(profile).Select(t => t.Name).FirstOrDefault(n => Same(n, own))
            ?? holiday ?? All(profile).Select(t => t.Name).FirstOrDefault(n => Same(n, profile.Theme)) ?? BuiltIn[0].Name;
    }

    /// <summary>What every key of a page starts from: its theme and the deck's sizes.</summary>
    internal static KeyStyle? StyleOf(Profile profile, string? page, bool night, string? holiday = null) => StyleOf(profile, Find(profile, NameFor(profile, page, holiday))!, night);

    internal static KeyStyle? StyleOf(Profile profile, DeckTheme theme, bool night)
    {
        var sizes = profile.Style is { } s ? new KeyStyle { TextSize = s.TextSize, IconSize = s.IconSize } : null;
        var style = KeyStyle.Merge(theme.StyleAt(night), sizes);
        if (HolidayScene.Of(theme.Scene) is not { } scene)
            return style;
        var settings = profile.Visuals?.Holidays ?? new HolidaySettings();
        return KeyStyle.Merge(style, new KeyStyle { Font = settings.Font })!.WithScene(new SceneKey(scene, settings.Movement));
    }

    /// <summary>The screensaver belongs to no page, so it takes the deck's theme. null = as before there were themes.</summary>
    internal static KeyStyle? SaverStyle(Profile profile, bool night, string? holiday = null) =>
        Find(profile, NameFor(profile, null, holiday)) is { AsBefore: false } theme ? theme.StyleAt(night) : null;

    /// <summary>A page's style for one key: its place decides which accent it gets, and a colour set on the key itself stays.</summary>
    internal static KeyStyle? ForKey(KeyStyle? page, Slot? slot, int key, int keys = 6)
    {
        var style = KeyStyle.Merge(page, slot?.Style);
        if (style?.Scene is { } scene)
        {
            // A key with a background or look of its own keeps it, and nothing of the scene.
            var columns = Runtime.DeckRuntime.ColumnsOf(keys);
            style = style.WithScene(slot?.Style is { Background: not null } or { Preset: not null } ? null
                : scene with { Key = key, Columns = columns, Rows = Math.Max(1, (keys + columns - 1) / columns) });
        }
        if (style?.Roles is not { } roles)
            return style;
        return KeyStyle.Merge(style, new KeyStyle
        {
            Roles = roles with { Key = key, Keep = slot is not null && HasOwnColor(slot), Brands = slot is not null && IsApps(slot), OwnField = slot?.Style?.Background is not null },
        });
    }

    private static bool HasOwnColor(Slot slot)
    {
        var settings = slot.Display is { Action.Length: > 0 } display ? display.Settings : slot.Settings;
        return settings is { ValueKind: JsonValueKind.Object } s && new[] { "color", "projectColor" }
            .Any(k => s.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 });
    }

    /// <summary>A connected app chooses its keys' colours itself.</summary>
    private static bool IsApps(Slot slot) => Connect.ConnectCatalog.Split(slot.Display is { Action.Length: > 0 } d ? d.Action : slot.Action) is not null;

    /// <summary>Changes when a key could look different.</summary>
    internal static string KeyOf(Profile profile) =>
        string.Join('\u0001', Slot.StyleKey(profile.Style), profile.Theme, JsonSerializer.Serialize(profile.Themes, ProfileJson.Options), string.Join('|', profile.Pages.Select(p => p.Value?.Theme)),
            JsonSerializer.Serialize(profile.Visuals?.Holidays, ProfileJson.Options));

    /// <summary>A name no other theme has, short enough for its card.</summary>
    public static string NewName(Profile profile, string wanted)
    {
        var stem = Clean(wanted);
        var name = stem;
        for (var i = 2; Find(profile, name) is not null; i++)
            name = $"{(stem.Length > MaxName - 3 ? stem[..(MaxName - 3)].TrimEnd() : stem)} {i}";
        return name;
    }

    internal static string Clean(string? name)
    {
        var text = new string([.. (name ?? "").Where(c => !char.IsControl(c))]).Trim();
        if (text.Length > MaxName)
            text = text[..(char.IsHighSurrogate(text[MaxName - 1]) ? MaxName - 1 : MaxName)].TrimEnd();
        return text.Length == 0 ? "My theme" : text;
    }

    /// <summary>Turns the looks of a profile older than themes into the theme "My deck". The deck looks the same afterwards.</summary>
    internal static void Migrate(Profile profile)
    {
        if (profile.Theme is null)
        {
            var (style, turn) = (profile.Style, profile.Visuals?.Theme);
            var theme = new DeckTheme { Look = style?.Preset, Font = style?.Font, AsBefore = true, Day = new ThemeColors { Background = style?.Background, Text = style?.TextColor } };
            if (turn is { TakesTurns: true })
            {
                var (day, night) = (turn.Day ?? ThemeLook.DefaultDay, turn.Night ?? ThemeLook.DefaultNight);
                var (dayLook, nightLook) = (day.Look ?? style?.Preset, night.Look ?? style?.Preset);
                theme = theme with
                {
                    Look = dayLook, NightLook = nightLook == dayLook ? null : nightLook ?? KeyStyle.Modern, Day = DeckPalettes.Of(day.Palette), Night = DeckPalettes.Of(night.Palette),
                };
            }
            var name = NewName(profile, Mine);
            profile.Themes[name] = theme;
            profile.Theme = name;
        }
        foreach (var taken in profile.Themes.Keys.Where(k => Holidays.Any(h => Same(h.Name, k))).ToList())
        {
            // Made before there was a built-in theme of this name.
            var (name, theme) = (NewName(profile, taken), profile.Themes[taken]);
            profile.Themes.Remove(taken);
            profile.Themes[name] = theme;
            if (Same(profile.Theme, taken))
                profile.Theme = name;
            foreach (var page in profile.Pages.Values.Where(p => Same(p?.Theme, taken)))
                page.Theme = name;
        }
        if (profile.Visuals?.Theme is { } settings)
        {
            settings.DayBrightness = settings.Day?.Brightness ?? settings.DayBrightness;
            settings.NightBrightness = settings.Night?.Brightness ?? settings.NightBrightness;
            settings.Day = settings.Night = null;
            if (settings.Switch == "never")
                settings.Switch = ThemeSettings.AlwaysNight;
        }
        if (profile.Style is { } old)
            profile.Style = old.TextSize is null && old.IconSize is null ? null : new KeyStyle { TextSize = old.TextSize, IconSize = old.IconSize };
    }
}
