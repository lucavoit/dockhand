namespace Dockhand.Core.Runtime;

/// <summary>State of the deck for the editor. <see cref="Frames"/> maps key index to a 144×144 PNG (null = empty key); it is null when nothing changed.</summary>
public sealed record DeckSnapshot(
    long Version,
    string Page,
    IReadOnlyList<string> Pages,
    string? Device,
    int Brightness,
    bool Asleep,
    int Keys,
    int Buttons,
    int Knobs,
    IReadOnlyDictionary<int, byte[]?>? Frames,
    bool Screensaver = false);
