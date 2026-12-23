using System.ComponentModel;
using System.Text.Json;
using Dockhand.Actions.Desktop;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;

namespace Dockhand.Actions.Deck;

public sealed class PageSettings : LabelSettings
{
    /// <summary>A page name, or "next", "previous", "home", "back".</summary>
    [Description("A page name, or \"next\", \"previous\", \"home\" (the home page), \"back\" (the page before this one).")]
    [Choices(ChoicesAttribute.Pages, "next", "previous", "home", "back")]
    public string Page { get; set; } = "next";
}

/// <summary>deck.page: switch page, or go back from a folder.</summary>
public sealed class PageAction(IDeckPages? pages = null) : LabelledAction<PageSettings>
{
    /// <summary>Without an icon of its own, the key looks like the page it leads to.</summary>
    protected override void OnSettings()
    {
        if (!string.IsNullOrEmpty(Settings.Icon) || pages?.FindPage(Settings.Page) is not { } page)
            return;
        Settings.Icon = page.Icon;
        if (string.IsNullOrEmpty(Settings.Color))
            Settings.Color = page.Color;
    }

    protected override string DefaultLabel => Settings.Page switch
    {
        "next" => "Next page",
        "previous" => "Prev page",
        "back" => "Back",
        "home" => "Home",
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
            case "home" when !Deck.Pages.Contains("home", StringComparer.OrdinalIgnoreCase): Deck.GoToPage(Deck.HomePage); break;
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

    [Description("Icon while on. With icons, the key shows the icon instead of an On/Off badge.")]
    [Icon]
    public string? OnIcon { get; set; }

    [Description("Icon while off.")]
    [Icon]
    public string? OffIcon { get; set; }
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
        canvas.Surface(accent, emphasis: _on ? 1 : 0);
        if (_on)
            canvas.AccentPill(accent);
        if ((_on ? Settings.OnIcon : Settings.OffIcon) is { Length: > 0 } icon && IconLibrary.Contains(icon))
        {
            canvas.IconAndLabel((x, y, size) => canvas.Icon(icon, x, y, size, _on ? accent : Theme.Dim),
                Settings.Label ?? Title ?? (_on ? Settings.OnLabel : Settings.OffLabel), Theme.Text, maxLines: 1, top: 20);
            return;
        }
        canvas.TextBlock(Settings.Label ?? Title ?? "Toggle", 58, 22, Theme.Text, 2, 25, FontWeight.Bold);
        var state = _on ? Settings.OnLabel : Settings.OffLabel;
        var offFill = canvas.Preset == KeyStyle.Modern ? Theme.Track : SkiaSharp.SKColors.White.WithAlpha(canvas.Preset == KeyStyle.Glass ? (byte)40 : (byte)200);
        canvas.Badge(state, 104, _on ? accent : offFill, _on ? KeyCanvas.Color("#111318") : Theme.Dim);
    }

    public override void RenderPlaceholder(KeyCanvas canvas) => Render(canvas);
}
