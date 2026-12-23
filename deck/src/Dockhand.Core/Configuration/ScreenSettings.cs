using System.ComponentModel;
using System.Text.Json.Serialization;
using Dockhand.Core.Actions;

namespace Dockhand.Core.Configuration;

/// <summary>profile.json <c>"screen"</c>: what the deck does when nobody touches it.</summary>
public sealed class ScreenSettings
{
    [Description("Show the screensaver after this many minutes without input. 0 = never.")]
    public int ScreensaverAfterMinutes { get; set; }

    [Description("Show the screensaver while Windows is locked. The deck ignores presses until you unlock.")]
    public bool ScreensaverWhenLocked { get; set; } = true;

    [Description("A picture or animated GIF spread across all keys. Empty: a black screen.")]
    [Icon]
    public string? ScreensaverImage { get; set; }

    public const string Fill = "fill", Fit = "fit", Stretch = "stretch", Tile = "tile", Center = "center";

    [Description("Fill: covers all keys, edges are cut off. Fit: the whole picture. Stretch: the whole picture, distorted to cover all keys. Tile: repeats it in its own size. Center: once, in its own size.")]
    [Choices(Fill, Fit, Stretch, Tile, Center)]
    public string ScreensaverFit { get; set; } = Fill;

    [Description("Size of the picture in percent, on top of the choice above. 10\u20131000.")]
    public int ScreensaverScale { get; set; } = 100;

    [Description("Colour where the picture doesn't reach. Empty: black.")]
    [Color]
    public string? ScreensaverBackground { get; set; }

    [Description("Show the time on the screensaver.")]
    public bool ScreensaverClock { get; set; } = true;

    [Description("Turn the screen off after this many minutes without input. 0 = never.")]
    public int SleepAfterMinutes { get; set; }

    [JsonIgnore]
    public bool IsDefault => ScreensaverAfterMinutes == 0 && ScreensaverWhenLocked && string.IsNullOrEmpty(ScreensaverImage) && ScreensaverClock && SleepAfterMinutes == 0 &&
        ScreensaverFit == Fill && ScreensaverScale == 100 && string.IsNullOrEmpty(ScreensaverBackground);
}
