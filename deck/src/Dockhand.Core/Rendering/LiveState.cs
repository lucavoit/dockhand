using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Serialization;
using Dockhand.Core.Actions;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>
/// A state an action can be in, such as "muted", with the look it has unless the key says otherwise.
/// The action draws it with <see cref="KeyCanvas.Live"/> in place of <see cref="KeyCanvas.Surface"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
public sealed class LiveStateAttribute(string id, string name, string color, string look = LiveLook.Icon) : Attribute
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Color { get; } = color;
    public string Look { get; } = look;

    /// <summary>Slowly brightens and dims. For what should catch the eye until someone reacts.</summary>
    public bool Pulse { get; init; }

    /// <summary>The state knows how far along it is, so it can also show as an edge, a level or a bar.</summary>
    public bool Progress { get; init; }

    public static IReadOnlyList<LiveStateAttribute> Of(Type? action) =>
        action is null ? [] : [.. action.GetCustomAttributes<LiveStateAttribute>()];
}

/// <summary>What a key says about one of its states; what is empty comes from the action.</summary>
public sealed class LiveLook
{
    public const string Icon = "icon", Frame = "frame", Glow = "glow", Fill = "fill", Edge = "edge", Level = "level", Bar = "bar";
    public static readonly string[] Simple = [Icon, Frame, Glow, Fill];
    public static readonly string[] Measured = [Edge, Level, Bar, Icon, Frame, Glow, Fill];

    [Color]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Color { get; set; }

    [DisplayName("Shows as")]
    [Choices(Icon, Frame, Glow, Fill, Edge, Level, Bar)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Look { get; set; }

    [DisplayName("Pulse slowly")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Pulse { get; set; }

    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrEmpty(Color) && string.IsNullOrEmpty(Look) && Pulse is null;

    /// <summary>Equal for equal looks; part of what decides whether a key is drawn afresh.</summary>
    internal static string KeyOf(IReadOnlyDictionary<string, LiveLook>? looks) =>
        looks is null ? "" : string.Join(';', looks.Where(l => !l.Value.IsEmpty).OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => $"{l.Key}={l.Value.Color}|{l.Value.Look}|{l.Value.Pulse}"));
}

/// <summary>What <see cref="KeyCanvas.Live"/> settled on: the state's colour and look.</summary>
public readonly record struct LiveShown(SKColor Color, string Look)
{
    /// <summary>True if the look itself shows how far along the state is.</summary>
    public bool ShowsProgress => Look is LiveLook.Edge or LiveLook.Level or LiveLook.Bar;
}

/// <summary>The states of one key, handed to its canvas with the style.</summary>
internal sealed record LiveKey(IReadOnlyList<LiveStateAttribute> States, IReadOnlyDictionary<string, LiveLook>? Own);
