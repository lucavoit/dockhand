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

    [Description("Show the time on the screensaver.")]
    public bool ScreensaverClock { get; set; } = true;

    [Description("Turn the screen off after this many minutes without input. 0 = never.")]
    public int SleepAfterMinutes { get; set; }

    [JsonIgnore]
    public bool IsDefault => ScreensaverAfterMinutes == 0 && ScreensaverWhenLocked && string.IsNullOrEmpty(ScreensaverImage) && ScreensaverClock && SleepAfterMinutes == 0;
}
