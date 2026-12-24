using System.Collections.Concurrent;
using System.Globalization;
using SkiaSharp;

namespace Dockhand.Core.Rendering.Scenes;

/// <summary>Short words for drawing a scene. Shapes are SVG path data, which keeps a drawing readable next to its numbers.</summary>
internal sealed class ScenePen(SKCanvas canvas)
{
    private static readonly ConcurrentDictionary<string, SKPath> Shapes = new();

    public SKCanvas Canvas => canvas;

    public static SKColor C(string hex, double alpha = 1) => KeyCanvas.Color(hex).WithAlpha((byte)(255 * Math.Clamp(alpha, 0, 1)));

    /// <summary>False if nothing in this circle can be seen, so it needn't be drawn. Each key shows a sixth of the scene.</summary>
    public bool Sees(double x, double y, double r) => !canvas.QuickReject(SKRect.Create((float)(x - r), (float)(y - r), (float)(2 * r), (float)(2 * r)));

    public void Circle(double x, double y, double r, SKColor color)
    {
        if (!Sees(x, y, r))
            return;
        using var paint = Fill(color);
        canvas.DrawCircle((float)x, (float)y, (float)r, paint);
    }

    public void Oval(double x, double y, double rx, double ry, SKColor color, double radians = 0)
    {
        using var paint = Fill(color);
        canvas.Save();
        canvas.RotateRadians((float)radians, (float)x, (float)y);
        canvas.DrawOval((float)x, (float)y, (float)rx, (float)ry, paint);
        canvas.Restore();
    }

    public void Box(double x, double y, double w, double h, SKColor color, double r = 0)
    {
        using var paint = Fill(color);
        canvas.DrawRoundRect((float)x, (float)y, (float)w, (float)h, (float)r, (float)r, paint);
    }

    /// <summary>A shape that is always the same.</summary>
    public void Shape(string data, SKColor color)
    {
        using var paint = Fill(color);
        canvas.DrawPath(Fixed(data), paint);
    }

    /// <summary>A shape that changes from picture to picture.</summary>
    public void Shape(FormattableString data, SKColor color)
    {
        using var paint = Fill(color);
        using var path = SKPath.ParseSvgPathData(data.ToString(CultureInfo.InvariantCulture));
        canvas.DrawPath(path, paint);
    }

    public void Shape(SKPath path, SKColor color)
    {
        using var paint = Fill(color);
        canvas.DrawPath(path, paint);
    }

    public void Line(string data, SKColor color, double width)
    {
        using var paint = Stroke(color, width);
        canvas.DrawPath(Fixed(data), paint);
    }

    public void Line(FormattableString data, SKColor color, double width)
    {
        using var paint = Stroke(color, width);
        using var path = SKPath.ParseSvgPathData(data.ToString(CultureInfo.InvariantCulture));
        canvas.DrawPath(path, paint);
    }

    public void Line(double x0, double y0, double x1, double y1, SKColor color, double width)
    {
        using var paint = Stroke(color, width);
        canvas.DrawLine((float)x0, (float)y0, (float)x1, (float)y1, paint);
    }

    /// <summary>Light around a point.</summary>
    public void Glow(double x, double y, double r, SKColor color)
    {
        if (!Sees(x, y, r))
            return;
        using var shader = SKShader.CreateRadialGradient(new SKPoint((float)x, (float)y), (float)r, [color, color.WithAlpha(0)], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawCircle((float)x, (float)y, (float)r, paint);
    }

    /// <summary>The whole width from one height to another, in colours that run into each other.</summary>
    public void Sky(double top, double bottom, params string[] colors)
    {
        using var shader = SKShader.CreateLinearGradient(new SKPoint(0, (float)top), new SKPoint(0, (float)bottom), [.. colors.Select(c => C(c))], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(0, (float)top, HolidayScene.Width, (float)(bottom - top), paint);
    }

    public void Star(double x, double y, double r, SKColor color)
    {
        using var path = new SKPath();
        for (var i = 0; i < 10; i++)
        {
            var (angle, reach) = (-Math.PI / 2 + i * Math.PI / 5, i % 2 == 0 ? r : r * 0.45);
            var point = new SKPoint((float)(x + reach * Math.Cos(angle)), (float)(y + reach * Math.Sin(angle)));
            if (i == 0)
                path.MoveTo(point);
            else
                path.LineTo(point);
        }
        path.Close();
        Shape(path, color);
    }

    /// <summary>Soft hills through these points, filled down to the bottom.</summary>
    public void Hills(SKColor color, params (float X, float Y)[] points)
    {
        using var path = new SKPath();
        path.MoveTo(points[0].X, points[0].Y);
        for (var i = 1; i < points.Length; i++)
        {
            var middle = (points[i - 1].X + points[i].X) / 2;
            path.CubicTo(middle, points[i - 1].Y, middle, points[i].Y, points[i].X, points[i].Y);
        }
        path.LineTo(points[^1].X, HolidayScene.Height);
        path.LineTo(points[0].X, HolidayScene.Height);
        path.Close();
        Shape(path, color);
    }

    /// <summary>Draws something that has its own origin at a place, at a size.</summary>
    public void At(double x, double y, double scale, Action<ScenePen> draw, double scaleX = 1)
    {
        canvas.Save();
        canvas.Translate((float)x, (float)y);
        canvas.Scale((float)(scale * scaleX), (float)scale);
        draw(this);
        canvas.Restore();
    }

    private static SKPath Fixed(string data) => Shapes.GetOrAdd(data, static d => SKPath.ParseSvgPathData(d) ?? new SKPath());

    private static SKPaint Fill(SKColor color) => new() { IsAntialias = true, Color = color };

    private static SKPaint Stroke(SKColor color, double width) =>
        new() { IsAntialias = true, Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = (float)width, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
}

/// <summary>Numbers that look random but are the same every time.</summary>
internal sealed class SceneDice(int seed)
{
    private int _state = seed;

    public double Next()
    {
        unchecked
        {
            _state = (_state ^ (int)((uint)_state >> 15)) * (1 | _state) + 0x6d2b79f5;
            return (uint)(_state ^ (int)((uint)_state >> 14)) / 4294967296.0;
        }
    }
}
