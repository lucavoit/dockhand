using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>What a key shows of its double and long press.</summary>
public static class PressMarks
{
    /// <summary>Whether the key wears the marks: its own choice, or else the deck's. In a key group only by its own choice, because a picture runs across it.</summary>
    public static bool Shows(Slot slot, PressSettings? deck, bool grouped = false) =>
        (slot.Double is not null || slot.Long is not null) && (slot.Marks ?? (!grouped && (deck?.Marks ?? true)));

    /// <summary>Two dots for a double press and a dash for a long one, in the corner that a menu's sign leaves free.</summary>
    public static void Draw(KeyCanvas canvas, bool twice, bool hold)
    {
        const float left = 9, top = 9, pad = 6, wide = 18, dot = 3.5f, line = 11;
        // One above the other, so that they stay clear of a wide picture.
        canvas.RoundRect(left, top, wide + 2 * pad, 18 + (twice && hold ? line : 0), 8, new SKColor(0x0B, 0x0E, 0x15, 200));
        var (x, y) = (left + pad, top + 9);
        if (twice)
        {
            canvas.Circle(x + dot + 0.5f, y, dot, Theme.Accent);
            canvas.Circle(x + wide - dot - 0.5f, y, dot, Theme.Accent);
            y += line;
        }
        if (hold)
            canvas.RoundRect(x, y - 2.75f, wide, 5.5f, 2.75f, Theme.Accent);
    }

    public static void Draw(KeyCanvas canvas, Slot slot) => Draw(canvas, slot.Double is not null, slot.Long is not null);

    /// <summary>A frame around the key that closes while it is held; <paramref name="part"/> is 0 to 1.</summary>
    public static void DrawHold(KeyCanvas canvas, float part)
    {
        const float edge = 6, radius = 16;
        var (near, far) = (edge, KeyCanvas.Size - edge);
        using var frame = new SKPath();
        // From the middle of the top edge, clockwise.
        frame.MoveTo(KeyCanvas.Center, near);
        frame.LineTo(far - radius, near);
        frame.ArcTo(far, near, far, near + radius, radius);
        frame.LineTo(far, far - radius);
        frame.ArcTo(far, far, far - radius, far, radius);
        frame.LineTo(near + radius, far);
        frame.ArcTo(near, far, near, far - radius, radius);
        frame.LineTo(near, near + radius);
        frame.ArcTo(near, near, near + radius, near, radius);
        frame.Close();
        using var measure = new SKPathMeasure(frame);
        using var done = new SKPath();
        if (!measure.GetSegment(0, measure.Length * Math.Clamp(part, 0, 1), done, true))
            return;
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 9, StrokeCap = SKStrokeCap.Round, Color = Theme.Accent };
        canvas.Canvas.DrawPath(done, paint);
    }

    /// <summary>The whole key for a moment: what just ran.</summary>
    public static void DrawRan(KeyCanvas canvas, ActionFace face)
    {
        canvas.Surface(face.Color, emphasis: 0.6f);
        canvas.IconAndLabel((x, y, size) =>
        {
            if (face.Icon is { } icon)
                icon(canvas, x, y, size);
            else
                canvas.Icon("check", x, y, size, canvas.IconColor(face.Color));
        }, face.Label, Theme.Text);
    }
}
