using System.Text.Json;
using System.Text.Json.Serialization;
using Dockhand.Core.Rendering;
using Dockhand.Device;

namespace Dockhand.Core.Configuration;

/// <summary>
/// profile.json: pages of keys, buttons and knobs. Plain JSON so it is easy to edit by hand,
/// diff and sync. Secrets never go here; actions reference them by name (see ISecretStore).
/// </summary>
public sealed class Profile
{
    /// <summary>Screen brightness 0–100.</summary>
    public int Brightness { get; set; } = 70;

    /// <summary>Page shown at start-up; defaults to the first page.</summary>
    public string? StartPage { get; set; }

    /// <summary>Force a model id (see DeviceModels) instead of auto-detecting by USB id.</summary>
    public string? Model { get; set; }

    /// <summary>Screensaver and sleep after idle.</summary>
    public ScreenSettings? Screen { get; set; }

    /// <summary>On-screen deck: shortcut and behaviour.</summary>
    public PopupSettings? Popup { get; set; }

    /// <summary>Phone and browser remote on the local network.</summary>
    public RemoteSettings? Remote { get; set; }

    /// <summary>Automatic backups into a folder.</summary>
    public BackupSettings? Backup { get; set; }

    /// <summary>Older profiles kept this at the top level; read it, but write <see cref="Screen"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int SleepAfterMinutes { get; set; }

    [JsonIgnore]
    public int EffectiveSleepMinutes => Screen is { SleepAfterMinutes: > 0 } s ? s.SleepAfterMinutes : SleepAfterMinutes;

    /// <summary>Deck-wide key style (font, text colour and size, background); keys can override it.</summary>
    public KeyStyle? Style { get; set; }

    public Dictionary<string, Page> Pages { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string FirstPage => StartPage is { } p && Pages.ContainsKey(p) ? p : Pages.Keys.FirstOrDefault() ?? "main";
}

public sealed class Page
{
    /// <summary>
    /// Programs this page belongs to, e.g. "Code" or "chrome.exe": the deck shows it while one of
    /// them is in front. null or empty = only by hand.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Apps { get; set; }

    /// <summary>The six display keys, left to right, top to bottom. null = empty.</summary>
    public List<Slot?> Keys { get; set; } = [];

    /// <summary>The three plain buttons below the keys.</summary>
    public List<Slot?> Buttons { get; set; } = [];

    /// <summary>The three knobs (turn and press).</summary>
    public List<Slot?> Knobs { get; set; } = [];

    public Slot? Get(Control control)
    {
        var list = control.Type switch
        {
            ControlType.Key => Keys,
            ControlType.Button => Buttons,
            _ => Knobs,
        };
        return control.Index < list.Count ? list[control.Index] : null;
    }
}

public sealed class Slot
{
    /// <summary>Action id, e.g. "system.hotkey" or "ai.usage".</summary>
    public string Action { get; set; } = "";

    /// <summary>Optional label for the default placeholder.</summary>
    public string? Title { get; set; }

    /// <summary>Action-specific settings, bound to the action's settings class.</summary>
    public JsonElement? Settings { get; set; }

    /// <summary>This key's style; overrides the profile's.</summary>
    public KeyStyle? Style { get; set; }

    /// <summary>Knobs only: what a press opens on the PC's screen, instead of the action's own press.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KnobPopup? Popup { get; set; }

    /// <summary>Identity used to decide whether a key's action must be re-created after an edit.</summary>
    internal string Fingerprint => Action + "\u0001" + Title + "\u0001" + (Settings?.GetRawText() ?? "") + "\u0001" + StyleKey(Style)
        + "\u0001" + KnobPopup.KeyOf(Popup);

    internal static string StyleKey(KeyStyle? style) =>
        style is null || style.IsEmpty ? "" : $"{style.Preset}|{style.Font}|{style.TextColor}|{style.TextSize}|{style.IconSize}|{style.Background}";
}

/// <summary>The popup a knob opens when pressed.</summary>
public sealed record KnobPopup
{
    public const int DefaultSeconds = 2;

    /// <summary>What to choose from: "toggl" (projects) or "media" (previous and next song).</summary>
    public string Show { get; init; } = "";

    /// <summary>How it looks, e.g. "list" or "dial"; empty = the first one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Look { get; init; }

    /// <summary>Seconds after the last turn until the choice is taken. Before the first turn it waits twice as long.</summary>
    public int Seconds { get; init; } = DefaultSeconds;

    /// <summary>What to offer, in this order, e.g. some Toggl projects; empty = everything.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<KnobPopupItem>? Items { get; init; }

    /// <summary>Equal for equal settings. Record equality compares the list by reference.</summary>
    public static string KeyOf(KnobPopup? popup) => popup is null ? "" : JsonSerializer.Serialize(popup, ProfileJson.Options);
}

/// <summary>One choice in a knob's popup. Name and colour are kept so it shows before the account has answered.</summary>
public sealed record KnobPopupItem(string Id, string Name, string? Color = null);

public static class ProfileJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static Profile Parse(string json) =>
        JsonSerializer.Deserialize<Profile>(json, Options) ?? new Profile();
}
