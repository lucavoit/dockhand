using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;

namespace Dockhand.Core.Configuration;

/// <summary>
/// profile.json's <c>"visuals"</c>: what makes the deck lively. Live states and animations are on unless
/// turned off here; switching between day and night and album colours change the whole deck, so they start off.
/// </summary>
public sealed class VisualSettings
{
    /// <summary>Keys change with what happens: muted, a running timer, a busy PC.</summary>
    [DisplayName("Live states")]
    [Description("Keys change with what happens: a muted mic, a running timer, a busy PC. Each key has its own colors under Live states on the key.")]
    public bool LiveStates { get; set; } = true;

    [HiddenSetting]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThemeSettings? Theme { get; set; }

    [HiddenSetting]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AlbumSettings? Album { get; set; }

    [HiddenSetting]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MotionSettings? Motion { get; set; }

    [HiddenSetting]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HolidaySettings? Holidays { get; set; }

    [JsonIgnore]
    public bool IsDefault => LiveStates && Theme is null && Album is null && Motion is null && Holidays is null;
}

/// <summary>When the deck shows its theme's day colours and when the night ones, and how bright it is then.</summary>
public sealed class ThemeSettings
{
    public const string AlwaysNight = "night", AlwaysDay = "day", ByTime = "time", ByWindows = "windows";

    /// <summary>Night all day unless chosen otherwise: keys are small screens, and dark is what decks and most themes start from.</summary>
    [DisplayName("Colors to show")]
    [Choices(AlwaysNight, AlwaysDay, ByTime, ByWindows)]
    public string Switch { get; set; } = AlwaysNight;

    /// <summary>True if day and night take turns.</summary>
    [JsonIgnore]
    public bool TakesTurns => Switch is ByTime or ByWindows;

    [DisplayName("Day starts at")]
    public string DayFrom { get; set; } = "07:00";

    [DisplayName("Night starts at")]
    public string NightFrom { get; set; } = "19:00";

    [DisplayName("Brightness by day")]
    [Description("In percent. A brightness knob still works until the next change.")]
    public int DayBrightness { get; set; } = 100;

    [DisplayName("Brightness at night")]
    [Description("In percent.")]
    public int NightBrightness { get; set; } = 70;

    /// <summary>Only read: profiles older than themes kept two looks here. See <see cref="Themes.Migrate"/>.</summary>
    [HiddenSetting]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThemeLook? Day { get; set; }

    [HiddenSetting]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThemeLook? Night { get; set; }

    /// <summary>Whether to show the night colours.</summary>
    public bool NightAt(DateTime now, Func<bool?> windowsIsDark) => Switch switch
    {
        ByTime => !IsDay(TimeOnly.FromDateTime(now)),
        ByWindows => windowsIsDark() != false,
        _ => Switch != AlwaysDay,
    };

    internal bool IsDay(TimeOnly now)
    {
        var (day, night) = (Parse(DayFrom, new TimeOnly(7, 0)), Parse(NightFrom, new TimeOnly(19, 0)));
        return day <= night ? now >= day && now < night : now >= day || now < night;
    }

    private static TimeOnly Parse(string? text, TimeOnly fallback) =>
        TimeOnly.TryParse(text, CultureInfo.InvariantCulture, out var time) ? time : fallback;
}

/// <summary>One of the two looks a profile had before there were themes.</summary>
public sealed class ThemeLook
{
    public string Palette { get; set; } = "ink";
    public string? Look { get; set; }
    public int Brightness { get; set; } = 100;

    internal static ThemeLook DefaultDay => new() { Palette = "paper" };
    internal static ThemeLook DefaultNight => new() { Brightness = 70 };
}

/// <summary>Colours from the cover of the song that plays.</summary>
public sealed class AlbumSettings
{
    public const string None = "none", Music = "music", All = "all";
    public const string Icons = "icons", Key = "key", Cover = "cover";

    [Description("Which keys take their colors from the cover. Warnings and live states keep theirs.")]
    [Choices(None, Music, All)]
    public string Keys { get; set; } = None;

    [Description("icons: only the icons. key: the background too, flowing across the deck. cover: the cover itself, spread over the keys.")]
    [Choices(Icons, Key, Cover)]
    public string Strength { get; set; } = Key;

    [DisplayName("Own colors while paused")]
    public bool BackWhenPaused { get; set; } = true;
}

/// <summary>Short movements when a key is pressed or the page changes.</summary>
public sealed class MotionSettings
{
    public const string None = "none";
    public const string Dip = "dip", Ripple = "ripple", Bounce = "bounce", Invert = "invert";
    public const string Flap = "split-flap", Slide = "slide", Deal = "deal", Fade = "fade";

    [DisplayName("Key press")]
    [Choices(Dip, Ripple, Bounce, Invert, None)]
    public string Press { get; set; } = Dip;

    [DisplayName("Page change")]
    [Description("A press during the change already counts for the new page.")]
    [Choices(Flap, Slide, Deal, Fade, None)]
    public string Page { get; set; } = Flap;

    [Description("How long a page change takes: about 0.3, 0.5 or 0.7 seconds.")]
    [Choices("quick", "normal", "calm")]
    public string Speed { get; set; } = "normal";

    /// <summary>Pictures in a page change, when the deck keeps up.</summary>
    [JsonIgnore]
    public int Pictures => Speed switch { "quick" => 4, "calm" => 11, _ => 7 };
}
