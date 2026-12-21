namespace AjazzDeck.Device;

public enum ControlType { Key, Button, Knob }

/// <summary>A physical control. Indices are zero-based and run left to right, top to bottom.</summary>
public readonly record struct Control(ControlType Type, int Index)
{
    public static Control Key(int index) => new(ControlType.Key, index);
    public static Control Button(int index) => new(ControlType.Button, index);
    public static Control Knob(int index) => new(ControlType.Knob, index);

    /// <summary>Only the six keys have a screen.</summary>
    public bool HasDisplay => Type == ControlType.Key;

    public override string ToString() => $"{Type.ToString().ToLowerInvariant()}{Index + 1}";
}

public enum InputKind { Down, Up, Turn }

/// <summary>A decoded input report. <see cref="Delta"/> is the number of knob ticks, + clockwise.</summary>
public readonly record struct InputEvent(Control Control, InputKind Kind, int Delta = 0);
