using System.ComponentModel;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering.Scenes;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>
/// How a key looks, on top of what its action draws: font, text colour and size, background.
/// The deck's comes from its theme (<see cref="Configuration.DeckTheme"/>) and the sizes in the profile's
/// <c>"style"</c>, a key's from the slot's <c>"style"</c>; a key's value wins. Works for every action without per-action code (see <see cref="KeyCanvas"/>).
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
    public bool IsEmpty => Preset is null && Font is null && TextColor is null && TextSize is null && IconSize is null && Background is null
        && !Adapt && Album is null && Live is null && Roles is null && Scene is null;

    // Set by the runtime for what is going on right now; never written to the profile.

    /// <summary>The background isn't the user's own choice: text and icons change colour where they couldn't be read on it.</summary>
    internal bool Adapt { get; init; }

    /// <summary>The colours of the song that plays.</summary>
    internal AlbumKey? Album { get; init; }

    /// <summary>The states this key can be in; null when live states are off.</summary>
    internal LiveKey? Live { get; init; }

    /// <summary>What the theme's colours stand for.</summary>
    internal ThemeRoles? Roles { get; init; }

    /// <summary>The key's piece of the moving picture behind the deck, in a holiday theme.</summary>
    internal SceneKey? Scene { get; init; }

    /// <summary>The same look with this piece of a scene, or with none.</summary>
    internal KeyStyle WithScene(SceneKey? scene) => new()
    {
        Preset = Preset, Font = Font, TextColor = TextColor, TextSize = TextSize, IconSize = IconSize, Background = Background,
        Adapt = Adapt, Album = Album, Live = Live, Roles = Roles, Scene = scene,
    };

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
            Adapt = key.Adapt || deck.Adapt,
            Album = key.Album ?? deck.Album,
            Live = key.Live ?? deck.Live,
            Roles = key.Roles ?? deck.Roles,
            Scene = key.Scene ?? deck.Scene,
        };
    }

    internal float Scale => Math.Clamp(TextSize ?? 100, 50, 200) / 100f;

    internal float IconScale => Math.Clamp(IconSize ?? 100, 50, 200) / 100f;

    internal SKColor? ParsedTextColor => TextColor is { } t && SKColor.TryParse(t, out var c) ? c : null;

    internal SKColor? ParsedBackground => Background is { } b && SKColor.TryParse(b, out var c) ? c : null;
}
