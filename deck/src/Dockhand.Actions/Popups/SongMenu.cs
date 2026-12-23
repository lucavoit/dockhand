using Dockhand.Actions.Desktop;
using Dockhand.Actions.Media;
using Dockhand.Core.Actions;
using Dockhand.Core.Popups;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.Popups;

/// <summary>What is playing, with previous and next on the two sides. A turn skips at once.</summary>
public sealed class SongMenu(NowPlayingService playing) : PopupMenu
{
    /// <summary>A quick flick of the knob is several ticks, but means one song.</summary>
    internal const long SkipGapMs = 350;
    private const long LitMs = 260;

    private long _skippedAt = long.MinValue / 2;
    private int _direction;

    /// <summary>The last skip, for tests.</summary>
    internal Task LastSkip { get; private set; } = Task.CompletedTask;

    public override SKSize Size => new(430, 226);

    public override void Turn(int delta)
    {
        var now = Environment.TickCount64;
        if (delta == 0 || now - _skippedAt < SkipGapMs)
            return;
        _skippedAt = now;
        _direction = Math.Sign(delta);
        var next = delta > 0;
        LastSkip = Task.Run(async () =>
        {
            if (!await playing.SkipAsync(next) && OperatingSystem.IsWindows())
                WindowsInput.Tap(next ? WindowsInput.MediaNext : WindowsInput.MediaPrevious);
        });
    }

    public override void Draw(KeyCanvas canvas)
    {
        var middle = Size.Width / 2;
        Arrow(canvas, 40, -1);
        Arrow(canvas, Size.Width - 40, +1);
        const float cover = 116, top = 20;
        var area = SKRect.Create(middle - cover / 2, top, cover, cover);
        if (playing.Find(null) is not { } track)
        {
            canvas.RoundRect(area.Left, area.Top, cover, cover, 14, canvas.Raised);
            canvas.Icon("music", middle, area.MidY, 52, Theme.Dim);
            canvas.Text("Nothing is playing", middle, 168, 18, Theme.Dim, FontWeight.SemiBold);
            return;
        }
        if (track.Cover is { } image)
        {
            canvas.Cover(image, area, 14);
        }
        else
        {
            canvas.RoundRect(area.Left, area.Top, cover, cover, 14, canvas.Raised);
            canvas.Icon("music", middle, area.MidY, 52, Theme.Dim);
        }
        if (canvas.Preset == KeyStyle.Cartoon)
            canvas.RoundRectOutline(area.Left, area.Top, cover, cover, 14, 4, KeyCanvas.Ink);
        const float text = 290;
        canvas.Text(canvas.Fit(track.Title, text, 18, FontWeight.SemiBold), middle, 164, 18, Theme.Text, FontWeight.SemiBold);
        canvas.Text(canvas.Fit(track.Artist, text, 14), middle, 185, 14, Theme.Dim);
        if (track.Progress is { } progress)
        {
            canvas.RoundRect(middle - text / 2, 201, text, 4, 2, canvas.Preset switch { KeyStyle.Glass => SKColors.White.WithAlpha(50), KeyStyle.Cartoon => SKColors.White, _ => new SKColor(0x2B, 0x35, 0x48) });
            canvas.RoundRect(middle - text / 2, 201, Math.Max(4, text * progress), 4, 2, canvas.Preset == KeyStyle.Cartoon ? KeyCanvas.Ink : Theme.Text);
        }
    }

    private void Arrow(KeyCanvas canvas, float x, int direction)
    {
        const float y = 104;
        var lit = _direction == direction && Environment.TickCount64 - _skippedAt < LitMs;
        if (lit)
            canvas.Circle(x, y, 23, new SKColor(0xF5, 0x9E, 0x0B));
        canvas.Icon(direction > 0 ? "skip-forward" : "skip-back", x, y, 26, lit ? new SKColor(0x1C, 0x12, 0x06) : Theme.Dim);
    }
}
