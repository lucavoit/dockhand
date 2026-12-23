using Dockhand.Core.Configuration;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>Colour arithmetic: what can be read on what.</summary>
internal static class Contrast
{
    public static double Luminance(SKColor c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.Red) + 0.7152 * Channel(c.Green) + 0.0722 * Channel(c.Blue);
    }

    public static double Between(SKColor a, SKColor b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    public static readonly SKColor Dark = new(0x15, 0x17, 0x1C);

    /// <summary>White or near-black, whichever reads better; white wins close calls, as it looks calmer on colour.</summary>
    public static SKColor InkOn(SKColor face) => Between(face, SKColors.White) >= Between(face, Dark) * 0.62 ? SKColors.White : Dark;

    /// <summary>The colour, moved towards white or black until it stands out from <paramref name="face"/>.</summary>
    public static SKColor Legible(SKColor color, SKColor face, double min = 3.2)
    {
        var alpha = color.Alpha;
        var to = Luminance(face) < 0.3 ? SKColors.White : SKColors.Black;
        for (var i = 0; i < 12 && Between(color, face) < min; i++)
            color = KeyCanvas.Mix(color, to, 0.12f);
        return color.WithAlpha(alpha);
    }
}

/// <summary>The colours of a day or night look.</summary>
internal static class DeckPalettes
{
    private static readonly Dictionary<string, (string Background, string Text)> All = new(StringComparer.OrdinalIgnoreCase)
    {
        ["paper"] = ("#f7f7f5", "#17191f"), ["sky"] = ("#bfe0f5", "#10294a"), ["citrus"] = ("#ffd43b", "#1b1a12"),
        ["ink"] = ("#1a1b20", "#ffffff"), ["harbour"] = ("#0c2a35", "#eaf6f2"), ["ember"] = ("#2a1210", "#ffe9d2"),
    };

    public static KeyStyle StyleOf(ThemeLook look)
    {
        var (background, text) = All.GetValueOrDefault(look.Palette, All["ink"]);
        return new KeyStyle { Preset = look.Look, Background = background, TextColor = text, Adapt = true };
    }
}

/// <summary>The three colours of a cover: its largest field, a second one that differs, and its most vivid spot.</summary>
public sealed record AlbumColors(SKColor Base, SKColor Support, SKColor Accent)
{
    public static AlbumColors From(SKImage cover)
    {
        const int side = 36;
        using var bitmap = new SKBitmap(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Black);
            canvas.DrawImage(cover, new SKRect(0, 0, side, side), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        // Similar pixels share a bucket: 8 steps per channel.
        var buckets = new Dictionary<int, (int Count, int R, int G, int B)>();
        foreach (var p in bitmap.Pixels)
        {
            var key = p.Red >> 5 << 6 | p.Green >> 5 << 3 | p.Blue >> 5;
            var b = buckets.GetValueOrDefault(key);
            buckets[key] = (b.Count + 1, b.R + p.Red, b.G + p.Green, b.B + p.Blue);
        }
        var colors = buckets.Values.OrderByDescending(b => b.Count)
            .Select(b => (b.Count, Color: new SKColor((byte)(b.R / b.Count), (byte)(b.G / b.Count), (byte)(b.B / b.Count)))).ToList();
        var main = colors.MaxBy(c => c.Count * (0.4 + Saturation(c.Color))).Color;
        var support = colors.Where(c => Distance(c.Color, main) > 70).OrderByDescending(c => c.Count * (0.3 + Saturation(c.Color)))
            .Select(c => (SKColor?)c.Color).FirstOrDefault() ?? main;
        var accent = colors.Where(c => c.Count > 1 && Distance(c.Color, main) > 90 && Distance(c.Color, support) > 55)
            .OrderByDescending(c => Math.Sqrt(c.Count) * Math.Pow(Saturation(c.Color), 2) * Math.Max(c.Color.Red, Math.Max(c.Color.Green, c.Color.Blue)))
            .Select(c => (SKColor?)c.Color).FirstOrDefault() ?? support;
        return new AlbumColors(main, support, accent);
    }

    private static double Saturation(SKColor c)
    {
        var max = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
        return max == 0 ? 0 : (max - Math.Min(c.Red, Math.Min(c.Green, c.Blue))) / (double)max;
    }

    private static double Distance(SKColor a, SKColor b) =>
        Math.Sqrt(Math.Pow(a.Red - b.Red, 2) + Math.Pow(a.Green - b.Green, 2) + Math.Pow(a.Blue - b.Blue, 2));
}

/// <summary>The cover's colours for one key, by its place on the deck.</summary>
internal sealed record AlbumKey(AlbumColors Colors, SKImage Cover, string Strength, int Column, int Row, int Columns, int Rows)
{
    /// <summary>0 at the top left key, 1 at the bottom right one.</summary>
    private float Place => (Column + Row) / (float)Math.Max(1, Columns + Rows - 2);

    /// <summary>The key's background: the cover's colours, toned down so that text stays readable.</summary>
    public SKColor Field(bool light)
    {
        SKColor Tone(SKColor c) => light
            ? KeyCanvas.Mix(c, SKColors.White, Contrast.Luminance(c) > 0.45 ? 0.1f : 0.45f)
            : KeyCanvas.Mix(c, SKColors.Black, Contrast.Luminance(c) > 0.35 ? 0.62f : 0.38f);
        return KeyCanvas.Mix(Tone(Colors.Base), Tone(Colors.Support), Place);
    }

    /// <summary>With only the icons coloured, neighbours take different colours of the cover.</summary>
    public SKColor Icon => Strength != AlbumSettings.Icons ? Colors.Accent
        : ((Column + Row) % 3) switch { 0 => Colors.Accent, 1 => Colors.Support, _ => Colors.Base };
}
