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

    [DisplayName("Look")]
    [Description("Modern is flat and quiet, Glass is frosted, Cartoon is bright with bold outlines.")]
    [Choices(Modern, Glass, Cartoon)]
    public string? Preset { get; set; }

    [Description("A font installed on this PC.")]
    [Choices(ChoicesAttribute.Fonts)]
    public string? Font { get; set; }

    [Description("For white and gray text. Gauges and warnings keep their color.")]
    [Color]
    public string? TextColor { get; set; }

    [Description("In percent, from 50 to 200. 100 is normal.")]
    public int? TextSize { get; set; }

    [Description("In percent, from 50 to 200. An icon stops growing before it touches the label.")]
    public int? IconSize { get; set; }

    [Description("The background of the key.")]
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
