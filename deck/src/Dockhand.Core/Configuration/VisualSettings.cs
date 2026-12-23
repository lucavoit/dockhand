using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;

namespace Dockhand.Core.Configuration;

/// <summary>
/// profile.json's <c>"visuals"</c>: what makes the deck lively. Live states and animations are on unless
/// turned off here; day and night looks and album colours change the whole deck, so they start off.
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

    [JsonIgnore]
    public bool IsDefault => LiveStates && Theme is null && Album is null && Motion is null;
}

/// <summary>When the deck wears its day look and when its night look.</summary>
public sealed class ThemeSettings
{
    public const string Never = "never", ByTime = "time", ByWindows = "windows";

    [Description("never: one look all day. time: at the times below. windows: when Windows changes between light and dark.")]
    [Choices(Never, ByTime, ByWindows)]
    public string Switch { get; set; } = Never;

    [DisplayName("Day starts at")]
    public string DayFrom { get; set; } = "07:00";

    [DisplayName("Night starts at")]
    public string NightFrom { get; set; } = "19:00";

    [HiddenSetting]
    public ThemeLook Day { get; set; } = DefaultDay;

    [HiddenSetting]
    public ThemeLook Night { get; set; } = DefaultNight;

    public static ThemeLook DefaultDay => new() { Palette = "paper", Brightness = 100 };
    public static ThemeLook DefaultNight => new() { Palette = "ink", Brightness = 70 };

    /// <summary>The look for this moment, or null while the deck has one look all day.</summary>
    public ThemeLook? At(DateTime now, Func<bool?> windowsIsDark) => Switch switch
    {
        ByTime => IsDay(TimeOnly.FromDateTime(now)) ? Day : Night,
        ByWindows => windowsIsDark() == false ? Day : Night,
        _ => null,
    };

    internal bool IsDay(TimeOnly now)
    {
        var (day, night) = (Parse(DayFrom, new TimeOnly(7, 0)), Parse(NightFrom, new TimeOnly(19, 0)));
        return day <= night ? now >= day && now < night : now >= day || now < night;
    }

    private static TimeOnly Parse(string? text, TimeOnly fallback) =>
        TimeOnly.TryParse(text, CultureInfo.InvariantCulture, out var time) ? time : fallback;
}

/// <summary>One of the two looks.</summary>
public sealed class ThemeLook
{
    [DisplayName("Colors")]
    [Choices("paper", "sky", "citrus", "ink", "harbour", "ember")]
    public string Palette { get; set; } = "ink";

    [Description("Without one, the look of all keys above.")]
    [Choices(KeyStyle.Modern, KeyStyle.Glass, KeyStyle.Cartoon)]
    public string? Look { get; set; }

    [Description("In percent. A brightness knob still works until the next change.")]
    public int Brightness { get; set; } = 100;

    internal string Key => $"{Palette}|{Look}|{Brightness}";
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
