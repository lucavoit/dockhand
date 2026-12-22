using System.ComponentModel;
using Dockhand.Core.Actions;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>
/// How a key looks, on top of what its action draws: font, text colour and size, background.
/// Set deck-wide in the profile's <c>"style"</c> and per key in a slot's <c>"style"</c>; a key's
/// value wins. Works for every action without per-action code (see <see cref="KeyCanvas"/>).
/// </summary>
public sealed class KeyStyle
{
    public const string Modern = "modern", Glass = "glass", Cartoon = "cartoon";

    [Description("Overall look. Modern: flat and quiet. Glass: frosted panel over soft colour. Cartoon: bright, bold outlines, rounded font.")]
    [Choices(Modern, Glass, Cartoon)]
    public string? Preset { get; set; }

    [Description("Font family installed on this PC. Empty: Segoe UI.")]
    [Choices(ChoicesAttribute.Fonts)]
    public string? Font { get; set; }

    [Description("Replaces white and grey text; coloured text (gauges, warnings) keeps its colour.")]
    [Color]
    public string? TextColor { get; set; }

    [Description("Text size in percent of normal, 50–200.")]
    public int? TextSize { get; set; }

    [Description("Icon size in percent of normal, 50–200. Icons stop growing where they would touch the label.")]
    public int? IconSize { get; set; }

    [Description("Background colour of the key.")]
    [Color]
    public string? Background { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Preset is null && Font is null && TextColor is null && TextSize is null && IconSize is null && Background is null;

    /// <summary>The key's own values over the deck-wide ones.</summary>
    public static KeyStyle? Merge(KeyStyle? deck, KeyStyle? key)
    {
        if (deck is null || deck.IsEmpty)
            return key is null || key.IsEmpty ? null : key;
        if (key is null || key.IsEmpty)
            return deck;
        return new KeyStyle
        {
            Preset = key.Preset ?? deck.Preset,
            Font = key.Font ?? deck.Font,
            TextColor = key.TextColor ?? deck.TextColor,
            TextSize = key.TextSize ?? deck.TextSize,
            IconSize = key.IconSize ?? deck.IconSize,
            Background = key.Background ?? deck.Background,
        };
    }

    internal float Scale => Math.Clamp(TextSize ?? 100, 50, 200) / 100f;

    internal float IconScale => Math.Clamp(IconSize ?? 100, 50, 200) / 100f;

    internal SKColor? ParsedTextColor => TextColor is { } t && SKColor.TryParse(t, out var c) ? c : null;

    internal SKColor? ParsedBackground => Background is { } b && SKColor.TryParse(b, out var c) ? c : null;
}
