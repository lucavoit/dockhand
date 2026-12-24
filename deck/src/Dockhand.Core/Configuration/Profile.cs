using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dockhand.Core.Actions;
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

    /// <summary>Timing and signs of double and long presses; null = the defaults.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PressSettings? Presses { get; set; }

    /// <summary>Phone and browser remote on the local network.</summary>
    public RemoteSettings? Remote { get; set; }

    /// <summary>Local interface for other apps (Dockhand Connect).</summary>
    public ConnectSettings? Connect { get; set; }

    /// <summary>Shortcuts from extra keyboards, macro pads and knobs that act as deck controls.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<InputBinding>? Inputs { get; set; }

    /// <summary>Only read: the pads of PR 32's profiles. <see cref="ProfileJson.Parse"/> turns them into pad pages.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, LegacyPad>? Pads { get; set; }

    /// <summary>The pad pages, by name. A pad is a page with a <see cref="Page.Pad"/> shape; the deck never shows it.</summary>
    public IEnumerable<KeyValuePair<string, Page>> PadPages() =>
        Pages.Where(p => p.Value.Pad is not null).OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>The slots of every pad with the control number each one stands for (see <see cref="InputBinding.PadControl"/>).</summary>
    public IEnumerable<(int Index, Slot Slot)> PadSlots()
    {
        var pad = 0;
        foreach (var (_, page) in PadPages())
        {
            for (var k = 0; k < page.Keys.Count; k++)
                if (page.Keys[k] is { } key)
                    yield return (InputBinding.PadControl(pad, k), key);
            for (var k = 0; k < page.Knobs.Count; k++)
                if (page.Knobs[k] is { } knob)
                    yield return (InputBinding.PadControl(pad, PadShape.KnobOffset + k), knob);
            pad++;
        }
    }

    /// <summary>Every shortcut an extra input sends: the ones mapped to deck controls and the keys of the pads.</summary>
    public IEnumerable<InputBinding> AllInputs()
    {
        foreach (var input in Inputs ?? [])
            yield return input;
        foreach (var (index, slot) in PadSlots())
            foreach (var input in slot.Inputs(index))
                yield return input;
    }

    /// <summary>Automatic backups into a folder.</summary>
    public BackupSettings? Backup { get; set; }

    /// <summary>Older profiles kept this at the top level; read it, but write <see cref="Screen"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int SleepAfterMinutes { get; set; }

    [JsonIgnore]
    public int EffectiveSleepMinutes => Screen is { SleepAfterMinutes: > 0 } s ? s.SleepAfterMinutes : SleepAfterMinutes;

    /// <summary>Text and icon size of all keys; the rest of the deck's look is its <see cref="Theme"/>. Keys can override it.</summary>
    public KeyStyle? Style { get; set; }

    /// <summary>The deck's theme, by name: a built-in one or one of <see cref="Themes"/>.</summary>
    public string? Theme { get; set; }

    /// <summary>The user's own themes, by name.</summary>
    public Dictionary<string, DeckTheme> Themes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Live states, when it is night, album colours and animations.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VisualSettings? Visuals { get; set; }

    public Dictionary<string, Page> Pages { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Menus by name. A slot opens one with its <see cref="Slot.Menu"/>.</summary>
    public Dictionary<string, DeckMenu> Menus { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Upper and lower case don't matter, as for pages.</summary>
    public DeckMenu? FindMenu(string? name) =>
        name is null ? null : Menus.GetValueOrDefault(name) ?? Menus.FirstOrDefault(m => string.Equals(m.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The menus every profile has: kind and first name. They can be renamed, but not deleted.</summary>
    private static readonly (string Show, string Name)[] ReadyMade = [("toggl", "Toggl"), ("media", "Songs"), ("capture", "Capture"), ("latestCapture", "Latest capture"), ("pages", "Pages")];

    private string? FirstOfKind(string show) =>
        Menus.FirstOrDefault(m => string.Equals(m.Value?.Show, show, StringComparison.OrdinalIgnoreCase)).Key;

    /// <summary>True for the first menu of a ready-made kind; further ones of that kind are ordinary menus.</summary>
    public bool IsReadyMade(string menu) =>
        ReadyMade.Any(r => string.Equals(FirstOfKind(r.Show), menu, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds the ready-made menus that are missing.</summary>
    internal void AddReadyMadeMenus()
    {
        foreach (var (show, name) in ReadyMade)
        {
            if (FirstOfKind(show) is null)
                Menus[NewMenuName(name)] = new DeckMenu { Show = show };
        }
    }

    /// <summary><paramref name="stem"/>, or with a number if there is such a menu already.</summary>
    public string NewMenuName(string stem)
    {
        var name = stem;
        for (var i = 2; FindMenu(name) is not null; i++)
            name = $"{stem} {i}";
        return name;
    }

    public string FirstPage => StartPage is { } p && Pages.TryGetValue(p, out var start) && start.Pad is null ? p : Pages.FirstOrDefault(x => x.Value.Pad is null).Key ?? "main";
}

public sealed class Page
{
    /// <summary>
    /// Programs this page belongs to, e.g. "Code" or "chrome.exe": the deck shows it while one of
    /// them is in front. null or empty = only by hand.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Apps { get; set; }

    /// <summary>Set for a pad's page: its shape. The deck never shows such a page; the pad's shortcuts press its keys.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PadShape? Pad { get; set; }

    /// <summary>Shown on the page's tab, in the menu of pages, and on "Go to page" keys without an icon of their own.</summary>
    [Description("Shown in the Pages menu, and on \u201CGo to page\u201D keys that have no icon of their own.")]
    [Icon]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Icon { get; set; }

    /// <summary>#rrggbb, for the same places.</summary>
    [Color]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Color { get; set; }

    /// <summary>The page's own theme, by name; null = the deck's.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Theme { get; set; }

    /// <summary>The six display keys, left to right, top to bottom. null = empty.</summary>
    public List<Slot?> Keys { get; set; } = [];

    /// <summary>Rectangles of keys that show one picture together. Their presses stay per key.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<KeyGroup>? Groups { get; set; }

    /// <summary>The group a display key belongs to on a deck with <paramref name="columns"/> columns, with the key's cell in it.</summary>
    public (KeyGroup Group, int Column, int Row)? GroupOf(int key, int columns)
    {
        foreach (var group in Groups ?? [])
        {
            if (group.CellOf(key, columns) is { } cell)
                return (group, cell.Column, cell.Row);
        }
        return null;
    }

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

    /// <summary>How this key shows the states of its picture, by state ("muted"); what is missing looks as the action wants.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, LiveLook>? Live { get; set; }

    /// <summary>
    /// What the key shows, when that is not the action's own picture: another action's face, e.g. a
    /// connected app's live value. The press still does <see cref="Action"/> (or opens <see cref="Menu"/>).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SlotDisplay? Display { get; set; }

    /// <summary>
    /// For a key in a <see cref="KeyGroup"/>: whether it names its action on the picture, "off", "icon", "text" or "both".
    /// null = what the group says.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Indicator { get; set; }

    /// <summary>The menu (by name, see <see cref="Profile.Menus"/>) a press opens, instead of the action's own press.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Menu { get; set; }

    /// <summary>What pressing twice quickly does; null = nothing of its own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExtraPress? Double { get; set; }

    /// <summary>What holding the control does; null = nothing of its own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExtraPress? Long { get; set; }

    /// <summary>
    /// With a <see cref="Double"/> or <see cref="Long"/>: the normal press runs at the first touch instead of
    /// waiting for what follows. A double or long press then runs it too.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PressAtOnce { get; set; }

    /// <summary>Whether the key shows that it has more presses; null = what <see cref="PressSettings.Marks"/> says.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Marks { get; set; }

    /// <summary>The double and the long press, if set.</summary>
    [JsonIgnore]
    public IEnumerable<ExtraPress> Extras => new[] { Double, Long }.OfType<ExtraPress>();

    /// <summary>True if nothing is shown or done here, so the control counts as empty.</summary>
    [JsonIgnore]
    public bool IsEmpty => Action.Length == 0 && Menu is null && Display is null or { Action.Length: 0 } && !Extras.Any();

    /// <summary>An early version kept a knob's menu here; <see cref="ProfileJson.Parse"/> moves it to <see cref="Profile.Menus"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DeckMenu? Popup { get; set; }

    /// <summary>
    /// On a pad's page: the shortcut the pad sends when this key is pressed, e.g. <c>Ctrl+Alt+Shift+F12</c> or <c>F13</c>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Chord { get; set; }

    /// <summary>On a pad's page, for a knob: the shortcuts for turning it left and right (each turns the action one step).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TurnLeft { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TurnRight { get; set; }

    /// <summary>The shortcuts this slot answers to, as stand-ins for the control numbered <paramref name="index"/>.</summary>
    internal IEnumerable<InputBinding> Inputs(int index)
    {
        foreach (var (chord, kind) in new[] { (Chord, InputBinding.Press), (TurnLeft, InputBinding.TurnLeft), (TurnRight, InputBinding.TurnRight) })
            if (!string.IsNullOrWhiteSpace(chord))
                yield return new InputBinding { Chord = chord, Control = "key", Index = index, Kind = kind };
    }

    /// <summary>Identity used to decide whether a key's action must be re-created after an edit.</summary>
    internal string Fingerprint => Action + "\u0001" + Title + "\u0001" + (Settings?.GetRawText() ?? "") + "\u0001" + StyleKey(Style)
        + "\u0001" + Menu + "\u0001" + Display?.Fingerprint + "\u0001" + Indicator + "\u0001" + LiveLook.KeyOf(Live)
        + "\u0001" + Double?.Fingerprint + "\u0001" + Long?.Fingerprint + "\u0001" + PressAtOnce + "\u0001" + Marks;

    internal static string StyleKey(KeyStyle? style) =>
        style is null || style.IsEmpty ? "" : $"{style.Preset}|{style.Font}|{style.TextColor}|{style.TextSize}|{style.IconSize}|{style.Background}";
}

/// <summary>
/// How a pad is laid out: its page has <c>Rows</c> x <c>Columns</c> keys and some knobs, instead of the
/// deck's six keys, three buttons and three knobs.
/// </summary>
public sealed class PadShape
{
    public const int MaxSide = 8, MaxKnobs = 8;

    public int Rows { get; set; } = 2;
    public int Columns { get; set; } = 3;
    public int Knobs { get; set; }

    [JsonIgnore]
    public int KeyCount => Math.Clamp(Rows, 1, MaxSide) * Math.Clamp(Columns, 1, MaxSide);

    /// <summary>The control number of the pad's <paramref name="key"/>, as the runtime knows it. Knobs come after the keys.</summary>
    internal const int KnobOffset = 80;
}

/// <summary>What version 0.5's first pads were stored as; read and turned into pages by <see cref="ProfileJson.Parse"/>.</summary>
public sealed class LegacyPad
{
    public List<Slot?> Keys { get; set; } = [];
}

/// <summary>The action whose picture a key shows, with its settings. Same shape as the key's own action.</summary>
public sealed class SlotDisplay
{
    public string Action { get; set; } = "";
    public JsonElement? Settings { get; set; }

    internal string Fingerprint => Action + "\u0001" + (Settings?.GetRawText() ?? "");
}

/// <summary>A menu on the PC's screen. Any control can open it; one knob turns and chooses.</summary>
public sealed record DeckMenu
{
    public const int DefaultSeconds = 4;

    /// <summary>The kind whose entries are written in the profile.</summary>
    public const string Own = "own";

    /// <summary>What it offers: "own" (<see cref="Entries"/>), "toggl" (projects), "media" (previous and next song), "capture", "latestCapture" or "pages" (the deck's pages).</summary>
    public string Show { get; init; } = Own;

    /// <summary>How it looks, e.g. "list" or "dial"; empty = the first one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Look { get; init; }

    /// <summary>The knob that turns and chooses: 0 = left, 1 = big, 2 = right.</summary>
    public int Knob { get; init; } = 1;

    /// <summary>Seconds without a turn until it closes and takes the choice, if there was a turn. 0 = only a press closes it.</summary>
    public int Seconds { get; init; } = DefaultSeconds;

    /// <summary>Icon on keys that only open this menu.</summary>
    [Description("Shown on keys that only open this menu.")]
    [Icon]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Icon { get; init; }

    /// <summary>#rrggbb, for the same keys.</summary>
    [Color]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Color { get; init; }

    /// <summary>The menu's own look. What it leaves empty comes from the key that opens it, then from the deck.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KeyStyle? Style { get; init; }

    /// <summary>For "app": the list of a connected app to show, as <c>app/list</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Source { get; init; }

    /// <summary>
    /// For ready-made kinds: their entries in the order wanted, with own names and hidden ones. Of
    /// Toggl's projects only these are offered, unless <see cref="Others"/> is set; the other kinds
    /// always add what isn't listed at the end. Empty = everything.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<MenuPick>? Items { get; init; }

    /// <summary>For Toggl: offer the projects that aren't in <see cref="Items"/> too, after them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Others { get; init; }

    /// <summary>For "own": what can be chosen. Each entry is an action with its settings, as on a key.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Slot>? Entries { get; init; }

    /// <summary>Equal for equal menus. Record equality compares the lists by reference.</summary>
    public static string KeyOf(DeckMenu? menu) => menu is null ? "" : JsonSerializer.Serialize(menu, ProfileJson.Options);
}

/// <summary>One entry of a ready-made menu, e.g. a Toggl project. Name and colour are kept so it shows before the account has answered.</summary>
public sealed record MenuPick(string Id, string Name, string? Color = null)
{
    /// <summary>Your own name for it; empty = <see cref="Name"/>, or what the account calls it now.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hidden { get; init; }

    /// <summary>
    /// Puts a menu's entries in the order of the picks, without the hidden ones and with their own
    /// names. Entries that aren't picked follow, so new ones are never missed.
    /// </summary>
    public static IEnumerable<(T Entry, string? Label)> Arrange<T>(IReadOnlyList<MenuPick> picks, IReadOnlyList<T> entries, Func<T, string> id)
    {
        foreach (var pick in picks.DistinctBy(p => p.Id))
        {
            foreach (var entry in entries.Where(e => !pick.Hidden && id(e) == pick.Id).Take(1))
                yield return (entry, string.IsNullOrWhiteSpace(pick.Label) ? null : pick.Label);
        }
        foreach (var entry in entries.Where(e => picks.All(p => p.Id != id(e))))
            yield return (entry, null);
    }
}

public static class ProfileJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>
    /// Reads a profile. Older ones are brought up to date in memory; the file changes with the
    /// editor's next save.
    /// </summary>
    /// <summary>The first version of pads kept them in their own block; a pad is a page now, so the editor can edit it like one.</summary>
    private static void MigratePads(Profile profile)
    {
        foreach (var (name, old) in profile.Pads ?? [])
        {
            var count = old.Keys.Count;
            var columns = count <= 3 ? Math.Max(count, 1) : count <= 6 ? 3 : 4;
            var rows = Math.Max(1, (count + columns - 1) / columns);
            var page = new Page { Pad = new PadShape { Rows = rows, Columns = columns }, Keys = [.. old.Keys] };
            var at = name;
            for (var i = 2; profile.Pages.ContainsKey(at); i++)
                at = $"{name} {i}";
            profile.Pages[at] = page;
        }
        profile.Pads = null;
    }

    public static Profile Parse(string json)
    {
        var profile = JsonSerializer.Deserialize<Profile>(json, Options) ?? new Profile();
        MigratePads(profile);
        foreach (var page in profile.Pages.Values)
        {
            for (var knob = 0; knob < page?.Knobs.Count; knob++)
            {
                if (page.Knobs[knob] is not { Popup: { } popup } slot)
                    continue;
                popup = popup with { Knob = knob };
                var same = profile.Menus.FirstOrDefault(m => DeckMenu.KeyOf(m.Value) == DeckMenu.KeyOf(popup)).Key;
                slot.Menu ??= same ?? profile.NewMenuName(popup.Show switch { "toggl" => "Toggl", "media" => "Songs", var other => other });
                profile.Menus.TryAdd(slot.Menu, popup);
                slot.Popup = null;
            }
        }
        profile.AddReadyMadeMenus();
        Themes.Migrate(profile);
        return profile;
    }
}
