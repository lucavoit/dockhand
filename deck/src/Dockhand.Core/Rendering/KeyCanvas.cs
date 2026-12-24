using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>
/// What an action draws on. Coordinates are a logical 144×144 square (the Stream Deck canvas
/// size your old plugins used), scaled as vectors to the device's real key size, so text stays
/// sharp at 60×60 or 64×64. <see cref="Canvas"/> gives raw SkiaSharp access when the helpers are
/// not enough.
/// </summary>
public sealed partial class KeyCanvas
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
    public void Clear(SKColor color)
    {
        if (OnScene())
        {
            Settle();
            return;
        }
        _face = Style?.ParsedBackground ?? color;
        Canvas.Clear(_face);
    }

    public void Clear(string hex) => Clear(Color(hex));

    /// <summary>The key's look: <see cref="KeyStyle.Modern"/> (default), glass or cartoon.</summary>
    public string Preset => Style?.Preset switch
    {
        KeyStyle.Glass => KeyStyle.Glass,
        KeyStyle.Cartoon => KeyStyle.Cartoon,
        _ => KeyStyle.Modern,
    };

    /// <summary>Ink colour of the cartoon look: outlines, icons and text.</summary>
    public static readonly SKColor Ink = new(0x1E, 0x1B, 0x2E);

    /// <summary>
    /// The standard key background in the current preset. <paramref name="accent"/> is the action's
    /// colour; <paramref name="baseColor"/> a background the action prefers (the style's background
    /// wins over both). <paramref name="emphasis"/> (0–1) makes the key stand out, e.g. a running timer.
    /// </summary>
    public void Surface(SKColor? accent = null, SKColor? baseColor = null, float emphasis = 0)
    {
        Backdrop(accent, baseColor, emphasis);
        Settle();
    }

    private void Backdrop(SKColor? accent, SKColor? baseColor, float emphasis)
    {
        if (OnScene())
            return;
        accent = accent is { } wanted ? Role(wanted) : null;
        if (AlbumSurface(emphasis))
            return;
        DrawSurface(accent, ThemedField(accent) ?? Style?.ParsedBackground, baseColor, emphasis);
    }

    private void DrawSurface(SKColor? accent, SKColor? background, SKColor? baseColor, float emphasis)
    {
        _face = FaceOf(accent, background ?? baseColor, emphasis);
        switch (Preset)
        {
            case KeyStyle.Glass:
                GlassSurface(accent ?? new SKColor(0x8B, 0x5C, 0xF6), background ?? baseColor, emphasis);
                break;
            case KeyStyle.Cartoon:
                CartoonSurface(accent, background, emphasis);
                break;
            default:
                Canvas.Clear(_face);
                break;
        }
    }

    private void GlassSurface(SKColor accent, SKColor? baseColor, float emphasis)
    {
        Canvas.Clear(baseColor ?? new SKColor(0x0B, 0x0D, 0x18));
        // Two soft colour blobs: the accent, and a cooler partner, under a frosted pane.
        var partner = Mix(accent, new SKColor(0x63, 0x66, 0xF1), 0.65f);
        Blob(30, 26, 100, accent.WithAlpha((byte)(170 + 85 * emphasis)));
        Blob(118, 122, 96, partner.WithAlpha(150));
        using (var pane = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(30) })
            Canvas.DrawRoundRect(2, 2, Size - 4, Size - 4, 18, 18, pane);
        using (var sheen = new SKPaint { IsAntialias = true })
        {
            sheen.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 2), new SKPoint(0, Center),
                [SKColors.White.WithAlpha(46), SKColors.White.WithAlpha(0)], SKShaderTileMode.Clamp);
            Canvas.DrawRoundRect(2, 2, Size - 4, Size - 4, 18, 18, sheen);
        }
        using var edge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, Color = SKColors.White.WithAlpha(70) };
        Canvas.DrawRoundRect(2.75f, 2.75f, Size - 5.5f, Size - 5.5f, 17, 17, edge);
    }

    private void Blob(float x, float y, float r, SKColor color)
    {
        using var paint = new SKPaint { IsAntialias = true };
        paint.Shader = SKShader.CreateRadialGradient(new SKPoint(x, y), r, [color, color.WithAlpha(0)], SKShaderTileMode.Clamp);
        Canvas.DrawRect(0, 0, Size, Size, paint);
    }

    private void CartoonSurface(SKColor? accent, SKColor? background, float emphasis)
    {
        var fill = background ?? (accent is { } a ? Mix(a, SKColors.White, 0.5f - 0.3f * emphasis) : new SKColor(0xFF, 0xF1, 0xC9));
        // A sticker out to the key's edges (the deck's own frame is border enough): the face with an
        // outline and a shine, on ink that shows as a hard shadow at the bottom right.
        Canvas.Clear(Ink);
        RoundRect(2, 2, Size - 7, Size - 7, 18, fill);
        using (var outline = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4, Color = Ink })
            Canvas.DrawRoundRect(2, 2, Size - 7, Size - 7, 18, 18, outline);
        using var shine = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(170) };
        Canvas.Save();
        Canvas.RotateDegrees(-30, 19, 15);
        Canvas.DrawOval(19, 15, 9, 4, shine);
        Canvas.Restore();
        Canvas.DrawCircle(33, 11, 2.5f, shine);
        // Everything drawn after this lands on the sticker's face: map the 144 canvas onto it.
        Canvas.Translate(2.1f, 2.1f);
        Canvas.Scale(0.95f);
    }

    /// <summary>
    /// Marks a key as active (e.g. a running timer): a short bar at the top in modern; glass and
    /// cartoon show it through <see cref="Surface"/>'s emphasis instead.
    /// </summary>
    public void AccentPill(SKColor accent, float width = 34)
    {
        if (Preset == KeyStyle.Modern)
            RoundRect(Center - width / 2, 12, width, 4, 2, Role(accent));
    }

    /// <summary>A pill-shaped badge with centred text, e.g. a toggle's On/Off.</summary>
    public void Badge(string text, float y, SKColor fill, SKColor textColor, float size = 15)
    {
        fill = Role(fill);
        var w = Math.Max(52, Measure(text, size, FontWeight.Bold) + 24);
        if (Preset == KeyStyle.Cartoon)
        {
            RoundRect(Center - w / 2, y, w, 24, 12, fill);
            RoundRectOutline(Center - w / 2, y, w, 24, 12, 3, Ink);
        }
        else
        {
            RoundRect(Center - w / 2, y, w, 24, 12, fill);
        }
        Text(text, Center, y + 17, size, textColor, FontWeight.Bold);
    }

    /// <summary>Colour for an icon in the current look: the accent, white on glass, ink on cartoon.</summary>
    public SKColor IconColor(SKColor accent) => Adapted(Preset switch
    {
        KeyStyle.Glass => SKColors.White,
        KeyStyle.Cartoon => Ink,
        _ => Tint(accent),
    });

    /// <summary>Fill for a raised area on a menu, such as a circle behind an icon.</summary>
    public SKColor Raised => Preset switch
    {
        KeyStyle.Glass => SKColors.White.WithAlpha(34),
        KeyStyle.Cartoon => SKColors.White,
        _ => Style?.Roles is null ? new SKColor(0x1B, 0x21, 0x30) : Mix(_face, Contrast.InkOn(_face), 0.08f),
    };

    private static SKColor Hue(SKColor c, float shift)
    {
        c.ToHsl(out var h, out var sat, out var l);
        return SKColor.FromHsl((h + shift * 360) % 360, Math.Max(sat, 60), Math.Clamp(l, 45, 65), c.Alpha);
    }

    public static readonly SKColor DefaultSurface = new(0x1A, 0x1B, 0x20);

    public static SKColor Mix(SKColor a, SKColor b, float t) => new(
        (byte)(a.Red + (b.Red - a.Red) * t), (byte)(a.Green + (b.Green - a.Green) * t),
        (byte)(a.Blue + (b.Blue - a.Blue) * t), a.Alpha);

    /// <summary>
    /// Draws a built-in icon (<see cref="IconLibrary"/>, e.g. "mic") centred on (cx, cy),
    /// <paramref name="size"/> wide, in the current look's icon colour. False if the name is unknown.
    /// </summary>
    public bool Icon(string name, float cx, float cy, float size, SKColor color)
    {
        if (IconLibrary.Path(name) is not { } path)
            return false;
        var u = size / 24f;
        using var paint = IconLibrary.Find(name)!.IsBrand
            ? Fill(IconColor(color))
            : Stroke(IconColor(color), Preset == KeyStyle.Cartoon ? 2.6f : 2f);
        paint.StrokeCap = SKStrokeCap.Round;
        paint.StrokeJoin = SKStrokeJoin.Round;
        Canvas.Save();
        Canvas.Translate(cx - 12 * u, cy - 12 * u);
        Canvas.Scale(u);
        if (_halo is { } halo)
        {
            using var around = Stroke(halo, (paint.Style == SKPaintStyle.Stroke ? paint.StrokeWidth : 0) + 2.3f);
            around.StrokeCap = SKStrokeCap.Round;
            around.StrokeJoin = SKStrokeJoin.Round;
            Canvas.DrawPath(path, around);
        }
        Canvas.DrawPath(path, paint);
        Canvas.Restore();
        return true;
    }

    /// <summary>
    /// A simple line icon centred on (<paramref name="cx"/>, <paramref name="cy"/>), <paramref name="size"/> wide.
    /// Names: next, previous, back, page, playPause, play, stop, mute, volumeUp, volumeDown, keyboard, launch,
    /// link, text, layers, toggle, clock.
    /// </summary>
    public bool Glyph(string name, float cx, float cy, float size, SKColor color)
    {
        var u = size / 24f; // icons are designed on a 24-unit grid
        float X(float v) => cx + (v - 12) * u;
        float Y(float v) => cy + (v - 12) * u;
        if (_halo is { } halo)
        {
            // The same drawing once more underneath, a little wider all around.
            using var spread = SKImageFilter.CreateDilate(1.15f * u, 1.15f * u);
            using var tone = SKColorFilter.CreateBlendMode(halo, SKBlendMode.SrcIn);
            using var around = new SKPaint { ImageFilter = spread, ColorFilter = tone };
            _halo = null;
            Canvas.SaveLayer(around);
            Glyph(name, cx, cy, size, color);
            Canvas.Restore();
            _halo = halo;
        }
        color = IconColor(color);
        using var stroke = Stroke(color, (Preset == KeyStyle.Cartoon ? 2.9f : Preset == KeyStyle.Glass ? 2.0f : 1.9f) * u);
        stroke.StrokeCap = SKStrokeCap.Round;
        stroke.StrokeJoin = SKStrokeJoin.Round;
        using var fill = Fill(color);
        using var path = new SKPath();
        void Line(float x1, float y1, float x2, float y2) => Canvas.DrawLine(X(x1), Y(y1), X(x2), Y(y2), stroke);
        void Tri(float x1, float y1, float x2, float y2, float x3, float y3, bool filled = true)
        {
            using var t = new SKPath();
            t.MoveTo(X(x1), Y(y1)); t.LineTo(X(x2), Y(y2)); t.LineTo(X(x3), Y(y3)); t.Close();
            Canvas.DrawPath(t, filled ? fill : stroke);
        }
        void Speaker()
        {
            using var t = new SKPath();
            t.MoveTo(X(3), Y(9)); t.LineTo(X(7), Y(9)); t.LineTo(X(12), Y(4.5f)); t.LineTo(X(12), Y(19.5f)); t.LineTo(X(7), Y(15)); t.LineTo(X(3), Y(15)); t.Close();
            Canvas.DrawPath(t, fill);
        }
        switch (name)
        {
            case "next":
                Tri(4, 6, 12, 12, 4, 18); Tri(12, 6, 20, 12, 12, 18); break;
            case "previous":
                Tri(20, 6, 12, 12, 20, 18); Tri(12, 6, 4, 12, 12, 18); break;
            case "play":
                Tri(7, 4.5f, 19, 12, 7, 19.5f); break;
            case "playPause":
                Tri(3, 5, 12, 12, 3, 19); Line(15.5f, 6, 15.5f, 18); Line(20, 6, 20, 18); break;
            case "stop":
                RoundRect(X(5.5f), Y(5.5f), 13 * u, 13 * u, 2.5f * u, color); break;
            case "mute":
                Speaker(); Line(15.5f, 9, 21, 15); Line(21, 9, 15.5f, 15); break;
            case "volumeUp":
                Speaker(); Line(15, 12, 21, 12); Line(18, 9, 18, 15); break;
            case "volumeDown":
                Speaker(); Line(15, 12, 21, 12); break;
            case "page":
                Line(4, 12, 19, 12); Line(13.5f, 6.5f, 19, 12); Line(13.5f, 17.5f, 19, 12); break;
            case "back":
                Line(20, 12, 5, 12); Line(10.5f, 6.5f, 5, 12); Line(10.5f, 17.5f, 5, 12); break;
            case "keyboard":
                Canvas.DrawRoundRect(X(2.5f), Y(5.5f), 19 * u, 13 * u, 3 * u, 3 * u, stroke);
                foreach (var x in new[] { 7f, 10.3f, 13.7f, 17f })
                    Circle(X(x), Y(9.8f), 1.1f * u, color);
                Line(8, 14.5f, 16, 14.5f);
                break;
            case "launch":
                Canvas.DrawRoundRect(X(3.5f), Y(5), 15 * u, 15 * u, 3 * u, 3 * u, stroke);
                Line(11, 13, 20.5f, 3.5f); Line(14, 3.5f, 20.5f, 3.5f); Line(20.5f, 3.5f, 20.5f, 10);
                break;
            case "link":
                Canvas.DrawCircle(X(12), Y(12), 9 * u, stroke);
                Line(3, 12, 21, 12);
                Canvas.DrawOval(X(12), Y(12), 4 * u, 9 * u, stroke);
                break;
            case "text":
                Line(5, 6, 19, 6); Line(12, 6, 12, 19); break;
            case "layers":
                path.MoveTo(X(12), Y(3.5f)); path.LineTo(X(21), Y(8)); path.LineTo(X(12), Y(12.5f)); path.LineTo(X(3), Y(8)); path.Close();
                Canvas.DrawPath(path, stroke);
                Line(3, 12.5f, 12, 17); Line(12, 17, 21, 12.5f); Line(3, 16.5f, 12, 21); Line(12, 21, 21, 16.5f);
                break;
            case "toggle":
                Canvas.DrawRoundRect(X(2), Y(7), 20 * u, 10 * u, 5 * u, 5 * u, stroke);
                Circle(X(17), Y(12), 3 * u, color);
                break;
            case "clock":
                Canvas.DrawCircle(X(12), Y(12), 9 * u, stroke);
                Line(12, 7, 12, 12); Line(12, 12, 15.5f, 14);
                break;
            default:
                return false;
        }
        return true;
    }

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
        using var paint = Stroke(color == Actions.Theme.Track ? TrackColor : Adapted(Role(color)), strokeWidth);
        paint.StrokeCap = SKStrokeCap.Round;
        Canvas.DrawArc(new SKRect(cx - r, cy - r, cx + r, cy + r), startDeg, sweepDeg, useCenter: false, paint);
    }

    /// <summary>
    /// Draws text centred on <paramref name="x"/> with its baseline at <paramref name="y"/>.
    /// <paramref name="exactColor"/> ignores the style's text colour, for text on a picture.
    /// </summary>
    public void Text(string text, float x, float y, float size, SKColor color, FontWeight weight = FontWeight.Regular,
        SKTextAlign align = SKTextAlign.Center, bool exactColor = false)
    {
        using var font = Font(size, weight);
        using var paint = Fill(exactColor ? color : TextColor(color));
        using var around = _halo is { } halo && !exactColor ? Stroke(halo, size > 30 ? 7 : 5.5f) : null;
        if (around is not null)
            around.StrokeJoin = SKStrokeJoin.Round;
        if (font.ContainsGlyphs(text))
        {
            if (around is not null)
                Canvas.DrawText(text, x, y, align, font, around);
            Canvas.DrawText(text, x, y, align, font, paint);
            return;
        }
        var width = Measure(text, size, weight);
        x -= align switch { SKTextAlign.Center => width / 2, SKTextAlign.Right => width, _ => 0 };
        foreach (var (part, face) in Runs(text, font.Typeface))
        {
            using var partFont = new SKFont(face, font.Size) { Edging = SKFontEdging.Antialias, Subpixel = true };
            if (around is not null)
                Canvas.DrawText(part, x, y, SKTextAlign.Left, partFont, around);
            Canvas.DrawText(part, x, y, SKTextAlign.Left, partFont, paint);
            x += partFont.MeasureText(part);
        }
    }

    public float Measure(string text, float size, FontWeight weight = FontWeight.Regular)
    {
        using var font = Font(size, weight);
        if (font.ContainsGlyphs(text))
            return font.MeasureText(text);
        var width = 0f;
        foreach (var (part, face) in Runs(text, font.Typeface))
        {
            using var partFont = new SKFont(face, font.Size) { Subpixel = true };
            width += partFont.MeasureText(part);
        }
        return width;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, SKTypeface?> Fallback = new();

    /// <summary>
    /// Splits text by the font that can draw it. Fonts such as Fredoka only know Latin letters;
    /// symbols, Cyrillic or Japanese (song titles) come from a font that has them.
    /// </summary>
    private static List<(string Text, SKTypeface Face)> Runs(string text, SKTypeface main)
    {
        var runs = new List<(string, SKTypeface)>();
        var part = new System.Text.StringBuilder();
        var current = main;
        foreach (var rune in text.EnumerateRunes())
        {
            var face = main.ContainsGlyph(rune.Value) ? main
                : Fallback.GetOrAdd(rune.Value, static c => SKFontManager.Default.MatchCharacter(c)) ?? main;
            if (!ReferenceEquals(face, current) && part.Length > 0)
            {
                runs.Add((part.ToString(), current));
                part.Clear();
            }
            current = face;
            part.Append(rune.ToString());
        }
        if (part.Length > 0)
            runs.Add((part.ToString(), current));
        return runs;
    }

    /// <summary>Shortens text with "…" until it fits.</summary>
    public string Fit(string text, float maxWidth, float size, FontWeight weight = FontWeight.Regular)
    {
        if (Measure(text, size, weight) <= maxWidth)
            return text;
        while (text.Length > 1 && Measure(text + "…", size, weight) > maxWidth)
            text = text[..(char.IsLowSurrogate(text[^1]) && text.Length > 2 ? ^2 : ^1)];
        return text.TrimEnd() + "…";
    }

    /// <summary>A small centred status line with a dot in front, e.g. "● running". The dot is drawn, not a character.</summary>
    public void Status(string text, float y, SKColor color, SKColor dot, float size = 15)
    {
        const float r = 4.5f, gap = 6;
        var width = Measure(text, size, FontWeight.SemiBold);
        var left = Center - (width + 2 * r + gap) / 2;
        Circle(left + r, y - size * 0.33f * (Style?.Scale ?? 1f), r, dot);
        Text(text, left + 2 * r + gap, y, size, color, FontWeight.SemiBold, SKTextAlign.Left);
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

    /// <summary>
    /// Draws wrapped, centred lines starting at baseline <paramref name="y"/>. The line height
    /// grows with the style's text size, so bigger text never runs into the next line.
    /// </summary>
    public float TextBlock(string text, float y, float size, SKColor color, int maxLines, float lineHeight,
        FontWeight weight = FontWeight.Regular, float maxWidth = Size - 20)
    {
        foreach (var line in Wrap(text, maxWidth, size, maxLines, weight))
        {
            Text(line, Center, y, size, color, weight);
            y += lineHeight * LineScale;
        }
        return y;
    }

    /// <summary>How much taller lines get with the style's text size; never less than 1.</summary>
    public float LineScale => Math.Max(1f, Style?.Scale ?? 1f);

    /// <summary>An icon size with the style's icon size applied, for actions with their own layout.</summary>
    public float IconSize(float normal, float max) => Math.Min(normal * (Style?.IconScale ?? 1f), max);

    /// <summary>
    /// The standard key layout: an icon above a label at the bottom, or a large icon if there is no
    /// label. Applies the style's icon size; the icon never grows into the label.
    /// <paramref name="drawIcon"/> gets the centre and size to draw at. <paramref name="top"/> is
    /// the space kept free above the icon (more when an <see cref="AccentPill"/> is shown) and
    /// <paramref name="bottom"/> where the label ends (higher up to leave room for a status line).
    /// </summary>
    public void IconAndLabel(Action<float, float, float> drawIcon, string label, SKColor textColor, int maxLines = 2, float top = 8,
        float bottom = 136)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            drawIcon(Center, (top + Size - 8) / 2, IconSize(104, Size - 8 - top));
            return;
        }
        const float textSize = 21, gap = 8;
        var lineHeight = 24 * (Style?.Scale ?? 1f);
        var lines = Wrap(label, Size - 16, textSize, maxLines, FontWeight.SemiBold);
        var labelTop = bottom - lines.Count * lineHeight;
        var room = labelTop - gap - top;
        if (room >= 16)
            drawIcon(Center, top + room / 2, IconSize(74, room));
        for (var i = 0; i < lines.Count; i++)
            Text(lines[i], Center, labelTop + (i + 0.78f) * lineHeight, textSize, textColor, FontWeight.SemiBold);
    }

    /// <summary>
    /// Draws this key's part of a picture spread over a grid of keys (screensaver), placed like a
    /// desktop wallpaper: <paramref name="fit"/> is one of <see cref="Configuration.ScreenSettings"/>'s choices,
    /// <paramref name="zoom"/> makes the result larger or smaller.
    /// </summary>
    public void Spread(SKImage image, int column, int row, int columns, int rows, string fit = "fill", float zoom = 1)
    {
        var (width, height) = (columns * Size, rows * Size);
        var (x, y) = (width / image.Width, height / image.Height);
        var (scaleX, scaleY) = fit switch
        {
            Configuration.ScreenSettings.Fit => (Math.Min(x, y), Math.Min(x, y)),
            Configuration.ScreenSettings.Stretch => (x, y),
            Configuration.ScreenSettings.Tile or Configuration.ScreenSettings.Center => (1, 1),
            _ => (Math.Max(x, y), Math.Max(x, y)),
        };
        (scaleX, scaleY) = (scaleX * zoom, scaleY * zoom);
        if (fit == Configuration.ScreenSettings.Tile)
        {
            var place = SKMatrix.CreateScaleTranslation(scaleX, scaleY, -column * Size, -row * Size);
            using var paint = new SKPaint();
            using var shader = image.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, new SKSamplingOptions(SKCubicResampler.Mitchell), place);
            paint.Shader = shader;
            Canvas.DrawPaint(paint);
            return;
        }
        var (w, h) = (image.Width * scaleX, image.Height * scaleY);
        var dest = SKRect.Create((width - w) / 2 - column * Size, (height - h) / 2 - row * Size, w, h);
        Canvas.DrawImage(image, dest, new SKSamplingOptions(SKCubicResampler.Mitchell));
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

    /// <summary>Draws an image cropped to fill a rectangle with rounded corners.</summary>
    public void Cover(SKImage image, SKRect area, float radius, SKPaint? paint = null)
    {
        var scale = Math.Max(area.Width / image.Width, area.Height / image.Height);
        var (w, h) = (area.Width / scale, area.Height / scale);
        var source = SKRect.Create((image.Width - w) / 2, (image.Height - h) / 2, w, h);
        Canvas.Save();
        using (var clip = new SKRoundRect(area, radius))
            Canvas.ClipRoundRect(clip, antialias: true);
        // Covers are ~300 px and drawn at a fraction of that: mipmaps keep them from shimmering.
        Canvas.DrawImage(image, source, area, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        Canvas.Restore();
    }

    /// <summary>
    /// A picture as the whole key, in the frame of the current preset. Use it instead of
    /// <see cref="Surface"/>; <paramref name="shade"/> (0–1) darkens the lower part for text on top.
    /// </summary>
    public void Photo(SKImage image, float shade = 0, SKPaint? paint = null)
    {
        var cartoon = Preset == KeyStyle.Cartoon;
        var area = cartoon ? SKRect.Create(2, 2, Size - 7, Size - 7) : new SKRect(0, 0, Size, Size);
        CoversScene = true;
        Canvas.Clear(cartoon ? Ink : SKColors.Black);
        Cover(image, area, cartoon ? 18 : 0, paint);
        if (shade > 0)
        {
            using var dark = new SKPaint { IsAntialias = true };
            dark.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 36), new SKPoint(0, area.Bottom),
                [SKColors.Black.WithAlpha(0), SKColors.Black.WithAlpha((byte)(170 * shade)), SKColors.Black.WithAlpha((byte)(240 * shade))],
                [0, 0.45f, 1], SKShaderTileMode.Clamp);
            Canvas.DrawRoundRect(area, cartoon ? 18 : 0, cartoon ? 18 : 0, dark);
        }
        if (Preset == KeyStyle.Glass)
        {
            RoundRectOutline(2.75f, 2.75f, Size - 5.5f, Size - 5.5f, 17, 1.5f, SKColors.White.WithAlpha(90));
        }
        else if (cartoon)
        {
            RoundRectOutline(2, 2, Size - 7, Size - 7, 18, 4, Ink);
            Canvas.Translate(2.1f, 2.1f);
            Canvas.Scale(0.95f);
        }
    }

    private SKFont Font(float size, FontWeight weight) =>
        new(Typeface(weight), size * (Style?.Scale ?? 1f)) { Edging = SKFontEdging.Antialias, Subpixel = true };

    private static SKTypeface Embedded(string name)
    {
        using var stream = typeof(KeyCanvas).Assembly.GetManifestResourceStream("Fonts." + name)
            ?? throw new InvalidOperationException("Missing font " + name);
        return SKTypeface.FromStream(stream) ?? SKTypeface.Default;
    }

    // Fredoka (SIL OFL): the cartoon look's rounded font, shipped inside the app.
    private static readonly Lazy<SKTypeface> RoundMedium = new(() => Embedded("Fredoka-Medium.ttf"));
    private static readonly Lazy<SKTypeface> RoundSemiBold = new(() => Embedded("Fredoka-SemiBold.ttf"));
    private static readonly Lazy<SKTypeface> RoundBold = new(() => Embedded("Fredoka-Bold.ttf"));

    private SKTypeface Typeface(FontWeight weight)
    {
        if (Style?.Font is not { Length: > 0 } && Preset == KeyStyle.Cartoon)
        {
            return weight switch
            {
                FontWeight.Bold => RoundBold.Value,
                FontWeight.SemiBold => RoundSemiBold.Value,
                _ => RoundMedium.Value,
            };
        }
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
    private SKColor TextColor(SKColor requested) => Adapted(StyledText(requested));

    private SKColor StyledText(SKColor requested)
    {
        var custom = Style?.ParsedTextColor ?? (Preset == KeyStyle.Cartoon ? Ink : (SKColor?)null);
        if (custom is not { } c0)
            return requested;
        var customColor = c0;
        requested.ToHsv(out _, out var saturation, out var value);
        if (saturation > 20)
            return requested;
        var secondary = Math.Abs(value - 50) < 35;
        var alpha = (byte)(requested.Alpha * (secondary ? 0.7f : 1f) * customColor.Alpha / 255);
        return customColor.WithAlpha(alpha);
    }

    private static SKPaint Fill(SKColor color) => new() { Color = color, IsAntialias = true, Style = SKPaintStyle.Fill };

    private static SKPaint Stroke(SKColor color, float width) =>
        new() { Color = color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width };
}

public enum FontWeight { Regular, SemiBold, Bold }
