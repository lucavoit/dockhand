using Dockhand.Core.Configuration;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>Draws one moment of a movement: <c>p</c> runs from 0 (just started) to 1 (at rest).</summary>
internal static class KeyMotion
{
    private const float Size = KeyCanvas.Size, Half = Size / 2;

    /// <summary>What the deck hides between two keys, so a sliding page passes behind it.</summary>
    private const float Gap = 22;

    private static float Ease(float p) => 1 - MathF.Pow(1 - p, 3);

    /// <summary>A key while it is pressed. <paramref name="now"/> is its picture at rest.</summary>
    public static void Press(SKCanvas canvas, string kind, SKPicture now, float p)
    {
        canvas.Clear(SKColors.Black);
        switch (kind)
        {
            case MotionSettings.Dip:
                var scale = 1 - 0.17f * MathF.Sin(MathF.PI * Math.Min(1, p * 0.75f + 0.25f));
                canvas.Save();
                canvas.Scale(scale, scale, Half, Half);
                Whole(canvas, now);
                canvas.Restore();
                break;
            case MotionSettings.Bounce:
                Whole(canvas, now, 0, -22 * MathF.Abs(MathF.Sin(p * MathF.PI * 2)) * (1 - p));
                break;
            case MotionSettings.Invert:
                Whole(canvas, now);
                if (p < 0.6f)
                {
                    using var paint = new SKPaint { Color = SKColors.White, BlendMode = SKBlendMode.Difference };
                    canvas.DrawRect(0, 0, Size, Size, paint);
                }
                break;
            case MotionSettings.Ripple:
                Whole(canvas, now);
                using (var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke })
                {
                    ring.Color = SKColors.White.WithAlpha((byte)(217 * (1 - p)));
                    ring.StrokeWidth = 16 * (1 - p * 0.5f);
                    canvas.DrawCircle(Half, Half, 12 + 92 * Ease(p), ring);
                    ring.Color = SKColors.Black.WithAlpha((byte)(89 * (1 - p)));
                    ring.StrokeWidth = 3;
                    canvas.DrawCircle(Half, Half, 22 + 92 * Ease(p), ring);
                }
                break;
            default:
                Whole(canvas, now);
                break;
        }
    }

    /// <summary>A key on the way from one picture to another. The functions give the pictures of any key, for movements across the deck.</summary>
    public static void Change(SKCanvas canvas, string kind, Func<int, SKPicture?> before, Func<int, SKPicture?> after, float p, int key, int columns, int keys, int direction)
    {
        canvas.Clear(SKColors.Black);
        var (column, row) = (key % columns, key / columns);
        var (old, now) = (before(key), after(key));
        switch (kind)
        {
            case MotionSettings.Slide:
                var width = columns * (Size + Gap);
                var offset = Ease(p) * width * direction;
                for (var c = 0; c < columns && row * columns + c < keys; c++)
                {
                    var x = (c - column) * (Size + Gap) - offset;
                    Whole(canvas, before(row * columns + c), x);
                    Whole(canvas, after(row * columns + c), x + width * direction);
                }
                break;
            case MotionSettings.Deal:
                var q = Ease(Math.Clamp(p * (1 + 0.24f * (keys - 1)) - key * 0.24f, 0, 1));
                Whole(canvas, old);
                if (q > 0)
                {
                    canvas.DrawColor(SKColors.Black.WithAlpha((byte)(153 * q)), SKBlendMode.SrcOver);
                    Whole(canvas, now, 0, -(1 - q) * Size);
                }
                break;
            case MotionSettings.Flap:
                // The keys turn over one after another, like an old airport board.
                var last = (columns - 1 + (keys - 1) / columns) * 0.23f;
                Flap(canvas, old, now, Math.Clamp(p * (1 + last) - (column + row) * 0.23f, 0, 1));
                break;
            default:
                Whole(canvas, old);
                using (var fade = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * p)) })
                {
                    canvas.SaveLayer(new SKRect(0, 0, Size, Size), fade);
                    Whole(canvas, now);
                    canvas.Restore();
                }
                break;
        }
    }

    private static void Flap(SKCanvas canvas, SKPicture? old, SKPicture? now, float q)
    {
        HalfOf(canvas, now, top: true, 1, 0);
        HalfOf(canvas, old, top: false, 1, 0);
        var turn = MathF.Cos(q * MathF.PI);
        if (q < 0.5f)
            HalfOf(canvas, old, top: true, Math.Max(0.02f, turn), q * 0.9f);
        else
            HalfOf(canvas, now, top: false, Math.Max(0.02f, -turn), (1 - q) * 0.9f);
        if (q is > 0 and < 1)
        {
            using var hinge = new SKPaint { Color = SKColors.Black };
            canvas.DrawRect(0, Half - 1, Size, 2, hinge);
        }
    }

    private static void HalfOf(SKCanvas canvas, SKPicture? picture, bool top, float height, float shade)
    {
        canvas.Save();
        canvas.Scale(1, height, 0, Half);
        canvas.ClipRect(top ? new SKRect(0, 0, Size, Half) : new SKRect(0, Half, Size, Size));
        Whole(canvas, picture);
        if (shade > 0)
            canvas.DrawColor(SKColors.Black.WithAlpha((byte)(255 * shade)), SKBlendMode.SrcOver);
        canvas.Restore();
    }

    private static void Whole(SKCanvas canvas, SKPicture? picture, float x = 0, float y = 0)
    {
        if (x <= -Size || x >= Size)
            return;
        canvas.Save();
        canvas.Translate(x, y);
        canvas.ClipRect(new SKRect(0, 0, Size, Size)); // a picture starts by clearing everything it may touch
        if (picture is null)
            canvas.Clear(SKColors.Black);
        else
            canvas.DrawPicture(picture);
        canvas.Restore();
    }
}
