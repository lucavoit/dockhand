using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Core.Popups;

/// <summary>What a key with no action of its own shows: the menu it opens.</summary>
internal sealed class MenuKeyAction(string name, DeckMenu? menu, PopupMenuRegistration? kind, IMenuKeyState? state = null) : DeckAction
{
    private IDisposable? _watch;

    /// <summary>What goes on now must not come back from the frame cache later.</summary>
    public override bool IsAnimated => state is { IsLive: true };

    public override Task OnAppearAsync()
    {
        _watch = state?.Watch(Redraw);
        return Task.CompletedTask;
    }

    public override Task OnDisappearAsync()
    {
        _watch?.Dispose();
        _watch = null;
        return Task.CompletedTask;
    }

    public override void Render(KeyCanvas canvas)
    {
        if (state is { IsLive: true })
            state.Draw(canvas);
        else
            RenderPlaceholder(canvas);
    }

    public override void RenderPlaceholder(KeyCanvas canvas)
    {
        var icon = menu?.Icon is { Length: > 0 } own ? own : kind?.Icon ?? "list";
        var accent = kind?.AccentOf(menu) ?? Theme.Accent;
        canvas.Surface(accent);
        var image = IconLibrary.Contains(icon) ? null : AnimatedImage.Load(icon)?.FrameAt(TimeSpan.Zero);
        canvas.IconAndLabel((x, y, size) =>
        {
            if (image is null)
                canvas.Icon(icon, x, y, size, accent);
            else
                canvas.Image(image, x - size / 2, y - size / 2, size, menu?.Color is null ? null : canvas.IconColor(accent));
        }, Title ?? name, Theme.Text);
    }

    /// <summary>Three short lines in the corner of every key that opens a menu.</summary>
    public static void DrawSign(KeyCanvas canvas)
    {
        canvas.RoundRect(108, 10, 26, 22, 7, new SKColor(0x0B, 0x0E, 0x15, 190));
        for (var i = 0; i < 3; i++)
            canvas.RoundRect(113, 14.5f + i * 5, 16, 2.6f, 1.3f, Theme.Accent);
    }
}
