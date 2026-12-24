using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>
/// Puts a theme's accents in place of the colours actions draw with. Actions don't know about themes: they say
/// amber, blue or green, and those stand for the roles. Red always means stop or error, so it stays, and so does gray.
/// </summary>
internal sealed record ThemeRoles(ThemeColors Colors, string Icons)
{
    /// <summary>The key's place on the deck, which decides its accent when two take turns.</summary>
    public int Key { get; init; }

    /// <summary>The user gave this key a colour, so only its states follow the theme.</summary>
    public bool Keep { get; init; }

    /// <summary>Only Dockhand's amber follows the theme. Other colours mean something here: a project, an app.</summary>
    public bool Brands { get; init; }

    /// <summary>The key has a background of its own.</summary>
    public bool OwnField { get; init; }

    private static readonly SKColor[] Blues = [KeyCanvas.Color("#38bdf8"), KeyCanvas.Color("#22d3ee"), KeyCanvas.Color("#a78bfa")];
    private static readonly SKColor[] Greens = [Theme.Ok, KeyCanvas.Color("#a3e635")];
    private static readonly SKColor[] Pinks = [KeyCanvas.Color("#fb7185"), KeyCanvas.Color("#f472b6")];

    private static SKColor? Parse(string? hex) => hex is not null && SKColor.TryParse(hex, out var c) ? c : null;

    public SKColor Of(SKColor color)
    {
        var plain = color.WithAlpha(255);
        if (Keep || IsFixed(plain))
            return color;
        string? role;
        if (Brands)
            role = plain == Theme.Accent ? Colors.Accent : null;
        else if (Icons == DeckTheme.One)
            role = Colors.Accent;
        else if (Icons == DeckTheme.Two)
            role = Key % 2 == 0 ? Colors.Accent : Colors.Accent2;
        else
            role = plain == Theme.Accent || Pinks.Contains(plain) ? Colors.Accent : Blues.Contains(plain) ? Colors.Accent2 : Greens.Contains(plain) ? Colors.Active : null;
        return Parse(role)?.WithAlpha(color.Alpha) ?? color;
    }

    /// <summary>The colour of a live state: amber warns there.</summary>
    public SKColor? OfState(SKColor color) => Parse(color == Theme.Warn ? Colors.Warning : Greens.Contains(color) ? Colors.Active : Blues.Contains(color) ? Colors.Accent2 : null);

    private static bool IsFixed(SKColor color)
    {
        if (Pinks.Contains(color))
            return false;
        color.ToHsv(out var hue, out var saturation, out var value);
        return saturation <= 20 || value < 35 || hue is < 12 or > 348;
    }
}
