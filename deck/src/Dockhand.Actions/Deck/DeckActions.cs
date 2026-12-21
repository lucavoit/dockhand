using System.ComponentModel;
using System.Text.Json;
using Dockhand.Actions.Desktop;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;

namespace Dockhand.Actions.Deck;

public sealed class PageSettings : LabelSettings
{
    /// <summary>A page name, or "next", "previous", "back".</summary>
    [Description("A page name, or \"next\", \"previous\", \"back\".")]
    [Choices(ChoicesAttribute.Pages, "next", "previous", "back")]
    public string Page { get; set; } = "next";
}

/// <summary>deck.page: switch page, or go back from a folder.</summary>
public sealed class PageAction : LabelledAction<PageSettings>
{
    protected override string DefaultLabel => Settings.Page switch
    {
        "next" => "Next page",
        "previous" => "Prev page",
        "back" => "Back",
        var page => page,
    };

    protected override string? Glyph => Settings.Page is "back" or "previous" ? "back" : "page";
    protected override SkiaSharp.SKColor DefaultAccent => KeyCanvas.Color("#a78bfa");

    public override Task OnKeyDownAsync()
    {
        switch (Settings.Page)
        {
            case "next": Deck.NextPage(); break;
            case "previous": Deck.PreviousPage(); break;
            case "back": Deck.Back(); break;
            default: Deck.GoToPage(Settings.Page); break;
        }
        return Task.CompletedTask;
    }
}

public sealed class BrightnessSettings
{
    [Description("Brightness change per knob tick, in percent.")]
    public int Step { get; set; } = 5;
}

/// <summary>deck.brightness (knob): turn to change brightness, press to turn the screen off/on.</summary>
public sealed class BrightnessKnobAction : DeckAction<BrightnessSettings>
{
    public override Task OnTurnAsync(int ticks)
    {
        Deck.SetBrightness(Deck.Brightness + ticks * Settings.Step);
        return Task.CompletedTask;
    }

    public override Task OnKeyDownAsync()
    {
        if (Deck.IsAsleep)
            Deck.Wake();
        else
            Deck.Sleep();
        return Task.CompletedTask;
    }
}

public sealed class MultiSettings : LabelSettings
{
    public List<MultiStep> Steps { get; set; } = [];
}

public sealed class MultiStep
{
    public string Action { get; set; } = "";
    public JsonElement? Settings { get; set; }

    /// <summary>Pause after this step.</summary>
    public int DelayMs { get; set; }
}

/// <summary>deck.multi: runs several actions in order, with optional delays.</summary>
public sealed class MultiAction : LabelledAction<MultiSettings>
{
    protected override string DefaultLabel => "Multi";
    protected override string? Glyph => "layers";
    protected override SkiaSharp.SKColor DefaultAccent => KeyCanvas.Color("#fb7185");

    public override async Task OnKeyDownAsync()
    {
        foreach (var step in Settings.Steps)
        {
            await Deck.PressAsync(step.Action, step.Settings);
            if (step.DelayMs > 0)
                await Task.Delay(step.DelayMs);
        }
        ShowOk();
    }
}

public sealed class ToggleSettings : LabelSettings
{
    public MultiStep On { get; set; } = new();
    public MultiStep Off { get; set; } = new();
    public string OnLabel { get; set; } = "On";
    public string OffLabel { get; set; } = "Off";
}

/// <summary>deck.toggle: alternates between two actions and shows which state it is in.</summary>
public sealed class ToggleAction : DeckAction<ToggleSettings>
{
    private bool _on;

    public override async Task OnKeyDownAsync()
    {
        var step = _on ? Settings.Off : Settings.On;
        await Deck.PressAsync(step.Action, step.Settings);
        _on = !_on;
        Redraw();
    }

    public override void Render(KeyCanvas canvas)
    {
        var accent = Settings.Color is { } c ? KeyCanvas.Color(c) : Theme.Ok;
        canvas.Surface(_on ? accent : null, glow: 0.5f);
        canvas.AccentPill(_on ? accent : Theme.Track);
        canvas.TextBlock(Settings.Label ?? Title ?? "Toggle", 58, 22, Theme.Text, 2, 25, FontWeight.Bold);
        var state = _on ? Settings.OnLabel : Settings.OffLabel;
        var w = Math.Max(52, canvas.Measure(state, 15, FontWeight.Bold) + 24);
        canvas.RoundRect(KeyCanvas.Center - w / 2, 108, w, 24, 12, _on ? accent : Theme.Track);
        canvas.Text(state, KeyCanvas.Center, 125, 15, _on ? KeyCanvas.Color("#111318") : Theme.Dim, FontWeight.Bold);
    }

    public override void RenderPlaceholder(KeyCanvas canvas) => Render(canvas);
}
