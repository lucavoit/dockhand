using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Core.Popups;

/// <summary>
/// What a menu shows and does. One is created each time a menu opens. Constructor parameters come
/// from DI, and a <see cref="Services.DeckService"/> among them is started first, as for actions.
/// All members are called one at a time, so they need no locks.
/// </summary>
public abstract class PopupMenu
{
    /// <summary>The menu's name in the profile.</summary>
    public string Title { get; internal set; } = "";

    /// <summary>The look picked in the profile, or null for the first one.</summary>
    public string? Look { get; internal set; }

    /// <summary>What the profile limits the menu to, in this order; empty = everything.</summary>
    public IReadOnlyList<MenuPick> Only { get; internal set; } = [];

    /// <summary>The actions of a menu written in the profile.</summary>
    public IReadOnlyList<Slot> Entries { get; internal set; } = [];

    /// <summary>Runs an action's press on the deck; the text names it in an error message.</summary>
    protected internal Func<Slot, string, Task> Press { get; set; } = (_, _) => Task.CompletedTask;

    /// <summary>Takes over what the profile says.</summary>
    internal void Bind(string name, DeckMenu menu)
    {
        Title = name;
        Look = menu.Look;
        Only = menu.Items ?? [];
        Entries = menu.Entries ?? [];
    }

    /// <summary>Size of the panel in logical pixels.</summary>
    public abstract SKSize Size { get; }

    /// <summary>True for a round panel.</summary>
    public virtual bool Round => false;

    /// <summary>The knob was turned; positive = clockwise.</summary>
    public abstract void Turn(int delta);

    /// <summary>
    /// The menu is closing. Returns the work to do, or null if there is nothing to do.
    /// <paramref name="pressed"/> is false when the time ran out.
    /// </summary>
    public virtual Func<Task>? Choose(bool pressed) => null;

    /// <summary>Draws the content. The panel behind it and the time left are drawn already.</summary>
    public abstract void Draw(KeyCanvas canvas);
}

/// <summary>A kind of menu, by the id used as "show" in profile.json.</summary>
public sealed record PopupMenuRegistration(string Id, Type Type, string Name, string Description, IReadOnlyList<PopupMenuLook> Looks)
{
    /// <summary>An <see cref="Actions.ISettingOptions"/> with everything the menu can offer, if the list can be picked in the editor.</summary>
    public Type? Options { get; init; }

    /// <summary>For keys that only open such a menu, unless the profile sets them.</summary>
    public string Icon { get; init; } = "list";
    public SKColor Color { get; init; } = Actions.Theme.Accent;
}

/// <summary>One way to draw a menu.</summary>
public sealed record PopupMenuLook(string Id, string Name);

/// <summary>Puts popups on the screen.</summary>
public interface IPopupDisplay
{
    /// <summary>False where nothing can be shown; controls then keep their normal press.</summary>
    bool IsAvailable { get; }

    /// <summary>Shows or updates the popup. Must return quickly: it is called about 30 times a second.</summary>
    void Show(PopupPicture picture);

    void Hide();
}

/// <summary>Used where there is no screen to draw on (Linux, tests).</summary>
public sealed class NoPopupDisplay : IPopupDisplay
{
    public bool IsAvailable => false;
    public void Show(PopupPicture picture) { }
    public void Hide() { }
}

/// <summary>A picture of the popup with a transparent margin for its shadow, drawn at any scale.</summary>
public sealed class PopupPicture(SKSize panel, bool round, float opacity, float timeLeft, bool confirmed, Action<KeyCanvas> content)
{
    /// <summary>Space around the panel.</summary>
    public const float Margin = 28;

    private static readonly SKColor Back = new(0x10, 0x14, 0x1D);
    private static readonly SKColor Edge = new(0x37, 0x41, 0x5A);
    internal static readonly SKColor Amber = new(0xF5, 0x9E, 0x0B);

    public SKSize Size => new(panel.Width + 2 * Margin, panel.Height + 2 * Margin);
    public float Opacity => opacity;

    /// <summary>0–1: how much time is left before the popup closes by itself.</summary>
    public float TimeLeft => timeLeft;

    public void Paint(SKCanvas canvas, float scale)
    {
        canvas.Clear(SKColors.Transparent);
        canvas.Save();
        canvas.Scale(scale);
        canvas.Translate(Margin, Margin);
        var radius = round ? panel.Width / 2 : 18;
        using var shape = new SKRoundRect(SKRect.Create(panel.Width, panel.Height), radius);
        using (var shadow = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha(150) })
        using (shadow.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10))
        {
            canvas.Save();
            canvas.Translate(0, 6);
            canvas.DrawRoundRect(shape, shadow);
            canvas.Restore();
        }
        using (var fill = new SKPaint { IsAntialias = true, Color = Back })
            canvas.DrawRoundRect(shape, fill);

        var keys = new KeyCanvas(canvas);
        canvas.Save();
        canvas.ClipRoundRect(shape, antialias: true);
        content(keys);
        canvas.Restore();

        using (var edge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = confirmed ? 3 : 1, Color = confirmed ? Amber : Edge })
            canvas.DrawRoundRect(shape, edge);
        if (timeLeft > 0 && !confirmed)
        {
            if (round)
                keys.Arc(panel.Width / 2, panel.Height / 2, panel.Width / 2 - 2, -90, 359.9f * timeLeft, 3, Amber);
            else
                keys.RoundRect(18, panel.Height - 4, (panel.Width - 36) * timeLeft, 3, 1.5f, Amber);
        }
        canvas.Restore();
    }
}
