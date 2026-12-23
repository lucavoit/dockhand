using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Dockhand.Core.Configuration;

namespace Dockhand.Core.Actions;

/// <summary>Where an action is useful, so the editor only offers it there.</summary>
public enum ActionPlacement
{
    /// <summary>Does something on a press: any key, button or knob.</summary>
    Press,

    /// <summary>Needs turning: knobs only.</summary>
    Knob,

    /// <summary>Only shows something: keys with a screen.</summary>
    Screen,
}

/// <summary>
/// An action id, its class and how the editor shows it. <paramref name="Menu"/> is the kind of menu
/// that a knob with this action opens by itself, on a press and on a turn.
/// </summary>
public sealed record DeckActionRegistration(
    string Id,
    Type ActionType,
    string? Name = null,
    string? Group = null,
    string? Description = null,
    ActionPlacement Placement = ActionPlacement.Press,
    IReadOnlyList<SettingField>? Fields = null,
    Connect.ConnectActionDef? External = null,
    string? AppId = null,
    string? Menu = null)
{
    public string DisplayName => Name ?? Id;

    /// <summary>True if the action reacts to turning a knob.</summary>
    public bool CanTurn { get; } = AppId is not null
        ? Placement == ActionPlacement.Knob
        : ActionType.GetMethod(nameof(DeckAction.OnTurnAsync))?.DeclaringType != typeof(DeckAction);

    /// <summary>False for actions that are only a picture, such as the clock.</summary>
    public bool CanPress { get; } = AppId is not null
        ? Placement != ActionPlacement.Screen
        : ActionType.GetMethod(nameof(DeckAction.OnKeyDownAsync))?.DeclaringType != typeof(DeckAction)
        || ActionType.GetMethod(nameof(DeckAction.OnKeyUpAsync))?.DeclaringType != typeof(DeckAction);
}

/// <summary>Lists choices for a string setting. "@pages" stands for the profile's page names, "@fonts" for installed fonts.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ChoicesAttribute(params string[] values) : Attribute
{
    public const string Pages = "@pages";

    /// <summary>Stands for the font families installed on this PC.</summary>
    public const string Fonts = "@fonts";
    public IReadOnlyList<string> Values { get; } = values;
}

/// <summary>Marks a string setting as a #rrggbb colour.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ColorAttribute : Attribute;

/// <summary>The editor shows an icon picker: a built-in icon name or an image file.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class IconAttribute : Attribute;

/// <summary>Marks a string setting as multi-line text.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class MultilineAttribute : Attribute;

/// <summary>A setting few people need: the editor folds it away under "More options".</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AdvancedAttribute : Attribute;

/// <summary>Says what a text setting holds, so the editor can offer more than a text box.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class FormatAttribute(SettingFormat format) : Attribute
{
    public SettingFormat Format { get; } = format;
}

public enum SettingFormat
{
    Plain,

    /// <summary>A shortcut such as Ctrl+Shift+M, or a list of them: recorded by pressing the keys.</summary>
    Shortcut,

    /// <summary>A folder on this PC.</summary>
    Folder,

    /// <summary>A file on this PC.</summary>
    File,
}

public enum SettingKind { Text, Multiline, Number, Integer, Toggle, Color, Choice, List, Json, Icon, Options }

/// <summary>One field of an action's settings, as the editor shows it.</summary>
public sealed record SettingField(
    string Key,
    string Label,
    SettingKind Kind,
    string? Description,
    IReadOnlyList<string> Choices,
    JsonElement? Default,
    Type? OptionsSource = null,
    bool Advanced = false,
    SettingFormat Format = SettingFormat.Plain)
{
    /// <summary>True for the settings that only change how a key looks: label, color and icon.</summary>
    public bool IsLook => Key is "label" or "color" or "icon";
}

/// <summary>Reads the settings class of an action into fields, so the editor needs no per-action code.</summary>
public static class SettingsSchema
{
    public static Type? SettingsType(Type actionType)
    {
        for (var t = actionType; t is not null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(DeckAction<>))
                return t.GetGenericArguments()[0];
        }
        return null;
    }

    public static IReadOnlyList<SettingField> For(Type actionType) =>
        SettingsType(actionType) is { } settingsType ? ForSettings(settingsType) : [];

    /// <summary>Fields of any settings class, e.g. <see cref="Rendering.KeyStyle"/>.</summary>
    public static IReadOnlyList<SettingField> ForSettings(Type settingsType)
    {
        var defaults = Activator.CreateInstance(settingsType);
        var defaultJson = JsonSerializer.SerializeToElement(defaults, settingsType, ProfileJson.Options);

        // Base-class properties (label, colour, icon) first, then the action's own.
        var chain = new List<Type>();
        for (var t = settingsType; t is not null && t != typeof(object); t = t.BaseType)
            chain.Insert(0, t);

        var fields = new List<SettingField>();
        foreach (var type in chain)
        {
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (!p.CanRead || !p.CanWrite || p.GetCustomAttribute<HiddenSettingAttribute>() is not null)
                    continue;
                var key = ProfileJson.Options.PropertyNamingPolicy?.ConvertName(p.Name) ?? p.Name;
                JsonElement? def = defaultJson.TryGetProperty(key, out var d) && d.ValueKind != JsonValueKind.Null ? d.Clone() : null;
                fields.Add(new SettingField(
                    key,
                    p.GetCustomAttribute<DisplayNameAttribute>()?.DisplayName ?? Humanize(p.Name),
                    KindOf(p),
                    p.GetCustomAttribute<DescriptionAttribute>()?.Description,
                    p.GetCustomAttribute<ChoicesAttribute>()?.Values ?? [],
                    def,
                    p.GetCustomAttribute<OptionsFromAttribute>()?.Source,
                    p.GetCustomAttribute<AdvancedAttribute>() is not null,
                    p.GetCustomAttribute<FormatAttribute>()?.Format ?? SettingFormat.Plain));
            }
        }
        return fields;
    }

    private static SettingKind KindOf(PropertyInfo p)
    {
        var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
        if (p.GetCustomAttribute<ChoicesAttribute>() is not null)
            return SettingKind.Choice;
        if (p.GetCustomAttribute<OptionsFromAttribute>() is not null)
            return SettingKind.Options;
        if (type == typeof(string))
        {
            if (p.GetCustomAttribute<ColorAttribute>() is not null)
                return SettingKind.Color;
            if (p.GetCustomAttribute<IconAttribute>() is not null)
                return SettingKind.Icon;
            return p.GetCustomAttribute<MultilineAttribute>() is not null ? SettingKind.Multiline : SettingKind.Text;
        }
        if (type == typeof(bool))
            return SettingKind.Toggle;
        if (type == typeof(int) || type == typeof(long))
            return SettingKind.Integer;
        if (type == typeof(double) || type == typeof(float) || type == typeof(decimal))
            return SettingKind.Number;
        if (type == typeof(List<string>) || type == typeof(string[]))
            return SettingKind.List;
        return SettingKind.Json;
    }

    internal static string Humanize(string name)
    {
        var words = System.Text.RegularExpressions.Regex.Split(name, "(?<=[a-z0-9])(?=[A-Z])");
        return string.Join(' ', words.Select((w, i) => i == 0 || w.All(char.IsUpper) ? w : w.ToLowerInvariant()));
    }
}
