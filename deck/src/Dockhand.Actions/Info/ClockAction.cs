using System.ComponentModel;
using System.Globalization;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;

namespace Dockhand.Actions.Info;

public sealed class ClockSettings
{
    [Description(".NET time format, e.g. HH:mm or h:mm tt.")]
    public string Format { get; set; } = "HH:mm";

    [Description(".NET date format for the second line; empty hides it.")]
    public string? DateFormat { get; set; } = "ddd d MMM";
}

/// <summary>info.clock: time and date, redrawn every few seconds (uploaded only when it changes).</summary>
public sealed class ClockAction : DeckAction<ClockSettings>
{
    public override Task OnAppearAsync()
    {
        RedrawEvery(TimeSpan.FromSeconds(5));
        return Task.CompletedTask;
    }

    public override void Render(KeyCanvas canvas)
    {
        var now = DateTime.Now;
        canvas.Surface(Theme.Accent, glow: 0.12f);
        canvas.Text(now.ToString(Settings.Format, CultureInfo.CurrentCulture), KeyCanvas.Center, Settings.DateFormat is null ? 86 : 76, 44, Theme.Text, FontWeight.Bold);
        if (Settings.DateFormat is { } date)
            canvas.Text(now.ToString(date, CultureInfo.CurrentCulture), KeyCanvas.Center, 112, 20, Theme.Dim, FontWeight.SemiBold);
    }

    public override void RenderPlaceholder(KeyCanvas canvas) => Render(canvas);
}
