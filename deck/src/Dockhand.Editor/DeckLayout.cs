namespace Dockhand.Editor;

/// <summary>
/// Where the knobs sit on an AKP03: right of the keys, the big knob 2 on top and the small
/// knobs 1 and 3 side by side under it. The device numbers them left, top, right.
/// </summary>
internal static class DeckLayout
{
    public readonly record struct Place(int Row, int Column, bool Wide);

    public static Place Knob(int index) => index switch
    {
        0 => new(1, 0, false),
        1 => new(0, 0, true),
        _ => new(1, 1, false),
    };
}
