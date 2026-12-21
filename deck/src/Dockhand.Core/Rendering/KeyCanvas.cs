using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>
/// What an action draws on. Coordinates are a logical 144×144 square (the Stream Deck canvas
/// size your old plugins used), scaled as vectors to the device's real key size, so text stays
/// sharp at 60×60 or 64×64. <see cref="Canvas"/> gives raw SkiaSharp access when the helpers are
/// not enough.
/// </summary>
public sealed class KeyCanvas
{
    public const float Size = 144f;
    public const float Center = Size / 2;

    // Segoe UI on Windows; a similar sans-serif elsewhere (tests, previews on Linux CI).
    private static readonly string[] Families = ["Segoe UI", "Inter", "Noto Sans", "DejaVu Sans", "Arial"];
    private static readonly SKTypeface Regular = Pick(SKFontStyle.Normal);
    private static readonly SKTypeface SemiBold = Pick(new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright));
    private static readonly SKTypeface Bold = Pick(SKFontStyle.Bold);

    private static SKTypeface Pick(SKFontStyle style)
    {
        foreach (var family in Families)
        {
            // Font managers return a fallback face for unknown names; only accept an exact family.
            if (SKFontManager.Default.MatchFamily(family, style) is { } face)
            {
                if (string.Equals(face.FamilyName, family, StringComparison.OrdinalIgnoreCase))
                    return face;
                face.Dispose();
            }
        }
        return SKTypeface.FromFamilyName(null, style) ?? SKTypeface.Default;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Family, FontWeight Weight), SKTypeface> Custom = new();

    internal KeyCanvas(SKCanvas canvas, KeyStyle? style = null)
    {
        Canvas = canvas;
        Style = style;
    }

    public SKCanvas Canvas { get; }

    /// <summary>The user's style for this key (font, text colour and size, background), already applied by the helpers.</summary>
    public KeyStyle? Style { get; }

    /// <summary>Installed font families, for the editor.</summary>
    public static IReadOnlyList<string> InstalledFonts() =>
        [.. SKFontManager.Default.FontFamilies.Where(f => !string.IsNullOrWhiteSpace(f) && !f.StartsWith('.')).Distinct().Order(StringComparer.OrdinalIgnoreCase)];

    public static SKColor Color(string hex) => SKColor.TryParse(hex, out var c) ? c : SKColors.Magenta;

    /// <summary>Fills the key; the style's background, if set, wins over <paramref name="color"/>.</summary>
    public void Clear(SKColor color) => Canvas.Clear(Style?.ParsedBackground ?? color);

    public void Clear(string hex) => Clear(Color(hex));

    public void Rect(float x, float y, float w, float h, SKColor color)
    {
        using var paint = Fill(color);
        Canvas.DrawRect(x, y, w, h, paint);
    }

    public void RoundRect(float x, float y, float w, float h, float r, SKColor color)
    {
        using var paint = Fill(color);
        Canvas.DrawRoundRect(x, y, w, h, r, r, paint);
    }

    public void RoundRectOutline(float x, float y, float w, float h, float r, float strokeWidth, SKColor color)
    {
        using var paint = Stroke(color, strokeWidth);
        Canvas.DrawRoundRect(x, y, w, h, r, r, paint);
    }

    public void Circle(float cx, float cy, float r, SKColor color)
    {
        using var paint = Fill(color);
        Canvas.DrawCircle(cx, cy, r, paint);
    }

    /// <summary>Arc stroke; angles in degrees, 0 = 3 o'clock, clockwise.</summary>
    public void Arc(float cx, float cy, float r, float startDeg, float sweepDeg, float strokeWidth, SKColor color)
    {
        using var paint = Stroke(color, strokeWidth);
        paint.StrokeCap = SKStrokeCap.Round;
        Canvas.DrawArc(new SKRect(cx - r, cy - r, cx + r, cy + r), startDeg, sweepDeg, useCenter: false, paint);
    }

    /// <summary>Draws text centred on <paramref name="x"/> with its baseline at <paramref name="y"/>.</summary>
    public void Text(string text, float x, float y, float size, SKColor color, FontWeight weight = FontWeight.Regular,
        SKTextAlign align = SKTextAlign.Center)
    {
        using var font = Font(size, weight);
        using var paint = Fill(TextColor(color));
        Canvas.DrawText(text, x, y, align, font, paint);
    }

    public float Measure(string text, float size, FontWeight weight = FontWeight.Regular)
    {
        using var font = Font(size, weight);
        return font.MeasureText(text);
    }

    /// <summary>Word-wraps to at most <paramref name="maxLines"/>, ending with "…" if it had to cut.</summary>
    public IReadOnlyList<string> Wrap(string text, float maxWidth, float size, int maxLines, FontWeight weight = FontWeight.Regular)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = line.Length == 0 ? word : line + " " + word;
            if (Measure(next, size, weight) > maxWidth && line.Length > 0)
            {
                lines.Add(line);
                line = word;
            }
            else
            {
                line = next;
            }
        }
        if (line.Length > 0)
            lines.Add(line);
        if (lines.Count > maxLines)
        {
            lines.RemoveRange(maxLines, lines.Count - maxLines);
            var last = lines[^1];
            while (last.Length > 1 && Measure(last + "…", size, weight) > maxWidth)
                last = last[..^1];
            lines[^1] = last + "…";
        }
        return lines;
    }

    /// <summary>Draws wrapped, centred lines starting at baseline <paramref name="y"/>.</summary>
    public float TextBlock(string text, float y, float size, SKColor color, int maxLines, float lineHeight,
        FontWeight weight = FontWeight.Regular, float maxWidth = Size - 20)
    {
        foreach (var line in Wrap(text, maxWidth, size, maxLines, weight))
        {
            Text(line, Center, y, size, color, weight);
            y += lineHeight;
        }
        return y;
    }

    /// <summary>Draws an image fitted into the square at (x, y), optionally recoloured by its alpha.</summary>
    public void Image(SKImage image, float x, float y, float size, SKColor? tint = null)
    {
        var scale = Math.Min(size / image.Width, size / image.Height);
        var w = image.Width * scale;
        var h = image.Height * scale;
        var dest = SKRect.Create(x + (size - w) / 2, y + (size - h) / 2, w, h);
        using var paint = new SKPaint { IsAntialias = true };
        if (tint is { } color)
            paint.ColorFilter = SKColorFilter.CreateBlendMode(color, SKBlendMode.SrcIn);
        Canvas.DrawImage(image, dest, new SKSamplingOptions(SKCubicResampler.Mitchell), paint);
    }

    private SKFont Font(float size, FontWeight weight) =>
        new(Typeface(weight), size * (Style?.Scale ?? 1f)) { Edging = SKFontEdging.Antialias, Subpixel = true };

    private SKTypeface Typeface(FontWeight weight)
    {
        if (Style?.Font is { Length: > 0 } family)
        {
            var face = Custom.GetOrAdd((family, weight), key =>
            {
                var style = key.Weight switch
                {
                    FontWeight.Bold => SKFontStyle.Bold,
                    FontWeight.SemiBold => new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright),
                    _ => SKFontStyle.Normal,
                };
                return SKFontManager.Default.MatchFamily(key.Family, style) ?? Regular;
            });
            return face;
        }
        return weight switch
        {
            FontWeight.Bold => Bold,
            FontWeight.SemiBold => SemiBold,
            _ => Regular,
        };
    }

    /// <summary>
    /// White, black and grey text takes the style's text colour; mid greys (secondary text) get it
    /// at reduced opacity so the hierarchy stays. Coloured text is left alone.
    /// </summary>
    private SKColor TextColor(SKColor requested)
    {
        if (Style?.ParsedTextColor is not { } custom)
            return requested;
        requested.ToHsv(out _, out var saturation, out var value);
        if (saturation > 20)
            return requested;
        var secondary = Math.Abs(value - 50) < 35;
        var alpha = (byte)(requested.Alpha * (secondary ? 0.7f : 1f) * custom.Alpha / 255);
        return custom.WithAlpha(alpha);
    }

    private static SKPaint Fill(SKColor color) => new() { Color = color, IsAntialias = true, Style = SKPaintStyle.Fill };

    private static SKPaint Stroke(SKColor color, float width) =>
        new() { Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width };
}

public enum FontWeight { Regular, SemiBold, Bold }
