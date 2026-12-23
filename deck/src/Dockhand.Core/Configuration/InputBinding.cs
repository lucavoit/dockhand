using System.ComponentModel;
using System.Text.Json.Serialization;
using Dockhand.Device;

namespace Dockhand.Core.Configuration;

/// <summary>
/// profile.json <c>"inputs"</c>: a shortcut sent by an extra keyboard, macro pad or knob that works
/// like a control of the deck. Press <c>Ctrl+Alt+Shift+F1</c> on the pad and the deck's key 1 is
/// pressed, on whatever page is showing, so actions, menus and styles work unchanged.
/// </summary>
public sealed class InputBinding
{
    /// <summary>The shortcut the pad sends, e.g. <c>Ctrl+Alt+Shift+F12</c> or <c>F13</c>.</summary>
    [Description("The shortcut the pad or knob sends, e.g. Ctrl+Alt+Shift+F12. A lone key is only allowed for F13 to F24.")]
    public string? Chord { get; set; }

    /// <summary><c>key</c>, <c>button</c> or <c>knob</c>.</summary>
    [Description("Which control of the deck it acts as: key, button or knob.")]
    public string Control { get; set; } = "key";

    /// <summary>Position from 0, as on the deck.</summary>
    [Description("Which one, counting from 0.")]
    public int Index { get; set; }

    /// <summary><c>press</c>, <c>turnLeft</c> or <c>turnRight</c> (turns are for knobs).</summary>
    [Description("What it does: press, turnLeft or turnRight.")]
    public string Kind { get; set; } = "press";

    /// <summary>Pad keys count from here, so they never clash with the deck's own keys: pad number x 100 + key.</summary>
    public const int PadBase = 1000;

    public static int PadControl(int pad, int key) => PadBase + pad * 100 + key;

    public const string Press = "press", TurnLeft = "turnLeft", TurnRight = "turnRight";

    /// <summary>The deck control this acts as, or null if the entry is not valid.</summary>
    [JsonIgnore]
    public Dockhand.Device.Control? Target => Control?.ToLowerInvariant() switch
    {
        "key" when Index >= 0 => new Dockhand.Device.Control(ControlType.Key, Index),
        "button" when Index >= 0 => new Dockhand.Device.Control(ControlType.Button, Index),
        "knob" when Index >= 0 => new Dockhand.Device.Control(ControlType.Knob, Index),
        _ => null,
    };

    /// <summary>Turns count -1 / +1; null for a press.</summary>
    [JsonIgnore]
    public int? Delta => Kind switch
    {
        TurnLeft => -1,
        TurnRight => 1,
        _ => null,
    };

    [JsonIgnore]
    public bool IsValid => Target is not null && !string.IsNullOrWhiteSpace(Chord)
        && Kind is Press or TurnLeft or TurnRight && (Delta is null || Target?.Type == ControlType.Knob || Index >= PadBase);

    /// <summary>The events that make the deck act as if the control had been used.</summary>
    public IEnumerable<InputEvent> Events()
    {
        if (Target is not { } control)
            yield break;
        if (Delta is { } delta)
        {
            yield return new InputEvent(control, InputKind.Turn, delta);
            yield break;
        }
        yield return new InputEvent(control, InputKind.Down);
        yield return new InputEvent(control, InputKind.Up);
    }
}
