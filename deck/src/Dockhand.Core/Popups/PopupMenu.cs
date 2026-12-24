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

    /// <summary>For menus of a connected app's list: <c>app/list</c>.</summary>
    public string? Source { get; internal set; }

    /// <summary>What the profile says about the entries: their order, names and hidden ones; empty = as they come.</summary>
    public IReadOnlyList<MenuPick> Picks { get; internal set; } = [];

    /// <summary>Whether a menu that is limited to its picks offers the others too.</summary>
    public bool Others { get; internal set; }

    /// <summary>The actions of a menu written in the profile.</summary>
    public IReadOnlyList<Slot> Entries { get; internal set; } = [];

    /// <summary>Runs an action's press on the deck; the text names it in an error message.</summary>
    protected internal Func<Slot, string, Task> Press { get; set; } = (_, _) => Task.CompletedTask;

    /// <summary>Takes over what the profile says.</summary>
    internal void Bind(string name, DeckMenu menu)
    {
        Title = name;
        Look = menu.Look;
        Source = menu.Source;
        Picks = menu.Items ?? [];
        Others = menu.Others;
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

    /// <summary>An <see cref="IMenuEntries"/> with the entries the menu always has, if they can be arranged in the editor.</summary>
    public Type? Entries { get; init; }

    /// <summary>An <see cref="IMenuKeyState"/> for keys that only open such a menu, or null.</summary>
    public Type? KeyState { get; init; }

    /// <summary>For keys that only open such a menu, unless the profile sets them.</summary>
    public string Icon { get; init; } = "list";
    public SKColor Color { get; init; } = Actions.Theme.Accent;

    /// <summary>The colour of a menu of this kind: on its key, and the tint of a glass or cartoon menu.</summary>
    public SKColor AccentOf(DeckMenu? menu) =>
        menu?.Color is { } c ? KeyCanvas.Color(c) : IconLibrary.KeyColor(menu?.Icon) ?? Color;
}

/// <summary>The entries of a ready-made menu, for the editor, from the PC or the profile: they can be sorted, renamed and hidden.</summary>
public interface IMenuEntries
{
    IReadOnlyList<MenuEntry> All(Profile profile);
}

/// <summary>One entry. The icon is a built-in one or an image file; empty = a dot in its color.</summary>
public sealed record MenuEntry(string Id, string Name, string Icon, SKColor Color);

/// <summary>
/// Lets a key that only opens a menu show that something is going on, e.g. a recording. Each key
/// gets one of its own; constructor parameters come from DI.
/// </summary>
public interface IMenuKeyState
{
    /// <summary>True while the key shows this instead of the menu's icon.</summary>
    bool IsLive { get; }

    /// <summary>Calls <paramref name="redraw"/> when the picture changes, until the result is disposed.</summary>
    IDisposable Watch(Action redraw);

    void Draw(KeyCanvas canvas);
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
public sealed class PopupPicture(SKSize panel, bool round, float opacity, float timeLeft, bool confirmed, Action<KeyCanvas> content,
    KeyStyle? style = null, SKColor? accent = null)
{
    /// <summary>Space around the panel.</summary>
    public const float Margin = 28;

    private static readonly SKColor Back = new(0x10, 0x14, 0x1D);
    private static readonly SKColor Edge = new(0x37, 0x41, 0x5A);
    internal static readonly SKColor Amber = new(0xF5, 0x9E, 0x0B);

    /// <summary>The style's text size makes the whole menu larger or smaller, so nothing runs out of room.</summary>
    private readonly float _zoom = style?.Scale ?? 1;

    public SKSize Size => new((panel.Width + 2 * Margin) * _zoom, (panel.Height + 2 * Margin) * _zoom);
    public float Opacity => opacity;

    /// <summary>0–1: how much time is left before the popup closes by itself.</summary>
    public float TimeLeft => timeLeft;

    public void Paint(SKCanvas canvas, float scale)
    {
        canvas.Clear(SKColors.Transparent);
        canvas.Save();
        canvas.Scale(scale * _zoom);
        canvas.Translate(Margin, Margin);
        // Grey text is hard to read on glass, so it becomes white with less opacity.
        var keys = new KeyCanvas(canvas, style is null ? null : new KeyStyle
        {
            Preset = style.Preset, Font = style.Font, Background = style.Background,
            TextColor = style.TextColor ?? (style.Preset == KeyStyle.Glass ? "#ffffff" : null),
            Adapt = style.Roles is not null, Roles = style.Roles is { } roles ? roles with { Brands = true, Keep = false } : null,
        });
        var main = keys.Role(Amber);
        var tint = keys.Role(accent ?? Amber);
        // A dark cartoon menu would swallow its outlines, so on a dark theme it stays bright.
        var cartoonBack = style?.ParsedBackground is { } own && (style.Roles is not { OwnField: false } || Contrast.Luminance(own) >= 0.2) ? own : KeyCanvas.Mix(tint, SKColors.White, 0.72f);
        keys.StandOn(keys.Preset switch
        {
            KeyStyle.Cartoon => cartoonBack,
            KeyStyle.Glass => KeyCanvas.Mix(style?.ParsedBackground ?? new SKColor(0x0B, 0x0D, 0x18), tint, 0.3f),
            _ => style?.ParsedBackground ?? Back,
        });
        var cartoon = keys.Preset == KeyStyle.Cartoon;
        using var shape = new SKRoundRect(SKRect.Create(panel.Width, panel.Height), round ? panel.Width / 2 : cartoon ? 24 : 18);
        Shadow(canvas, shape, cartoon);

        canvas.Save();
        canvas.ClipRoundRect(shape, antialias: true);
        switch (keys.Preset)
        {
            case KeyStyle.Glass:
                Glass(canvas, tint);
                break;
            case KeyStyle.Cartoon:
                canvas.Clear(cartoonBack);
                break;
            default:
                canvas.Clear(style?.ParsedBackground ?? Back);
                break;
        }
        content(keys);
        canvas.Restore();

        var (width, color) = keys.Preset switch
        {
            KeyStyle.Cartoon => (confirmed ? 7f : 4f, KeyCanvas.Ink),
            KeyStyle.Glass => (confirmed ? 3 : 1.5f, confirmed ? SKColors.White : SKColors.White.WithAlpha(80)),
            _ => (confirmed ? 3 : 1, confirmed ? main : style?.Roles is null ? Edge : KeyCanvas.Mix(keys.Face, Contrast.InkOn(keys.Face), 0.25f)),
        };
        using (var edge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width, Color = color })
            canvas.DrawRoundRect(shape, edge);
        if (timeLeft > 0 && !confirmed)
        {
            var bar = keys.Preset switch { KeyStyle.Cartoon => KeyCanvas.Mix(tint, KeyCanvas.Ink, 0.2f), KeyStyle.Glass => SKColors.White.WithAlpha(210), _ => main };
            if (round)
                keys.Arc(panel.Width / 2, panel.Height / 2, panel.Width / 2 - (cartoon ? 4.5f : 2), -90, 359.9f * timeLeft, cartoon ? 5 : 3, bar);
            else
                keys.RoundRect(cartoon ? 24 : 18, panel.Height - (cartoon ? 11 : 4), (panel.Width - (cartoon ? 48 : 36)) * timeLeft, cartoon ? 5 : 3, cartoon ? 2.5f : 1.5f, bar);
        }
        canvas.Restore();
    }

    private static void Shadow(SKCanvas canvas, SKRoundRect shape, bool hard)
    {
        using var shadow = new SKPaint { IsAntialias = true, Color = hard ? KeyCanvas.Ink : SKColors.Black.WithAlpha(150) };
        using var blur = hard ? null : SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 10);
        shadow.MaskFilter = blur;
        canvas.Save();
        canvas.Translate(hard ? 5 : 0, 6);
        canvas.DrawRoundRect(shape, shadow);
        canvas.Restore();
    }

    /// <summary>As on glass keys: soft colour under a frosted pane. A little of the screen shines through.</summary>
    private void Glass(SKCanvas canvas, SKColor tint)
    {
        canvas.DrawColor((style?.ParsedBackground ?? new SKColor(0x0B, 0x0D, 0x18)).WithAlpha(225), SKBlendMode.SrcOver);
        void Blob(float x, float y, float r, SKColor color)
        {
            using var paint = new SKPaint { IsAntialias = true };
            using var shader = SKShader.CreateRadialGradient(new SKPoint(x, y), r, [color, color.WithAlpha(0)], SKShaderTileMode.Clamp);
            paint.Shader = shader;
            canvas.DrawPaint(paint);
        }
        Blob(panel.Width * 0.18f, panel.Height * 0.1f, panel.Width * 0.7f, tint.WithAlpha(120));
        Blob(panel.Width * 0.88f, panel.Height * 0.95f, panel.Width * 0.65f, KeyCanvas.Mix(tint, new SKColor(0x63, 0x66, 0xF1), 0.65f).WithAlpha(120));
        canvas.DrawColor(SKColors.White.WithAlpha(14), SKBlendMode.SrcOver);
        using var sheen = new SKPaint { IsAntialias = true };
        using var light = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, panel.Height / 2),
            [SKColors.White.WithAlpha(36), SKColors.White.WithAlpha(0)], SKShaderTileMode.Clamp);
        sheen.Shader = light;
        canvas.DrawPaint(sheen);
    }
}
