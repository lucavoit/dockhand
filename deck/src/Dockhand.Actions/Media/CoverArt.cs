using SkiaSharp;

namespace Dockhand.Actions.Media;

internal static class CoverArt
{
    /// <summary>Bigger than a key ever shows; browsers hand out covers of 1000 px and more.</summary>
    private const int MaxSize = 300;

    public static SKImage? Decode(byte[] data, string app)
    {
        var image = SKImage.FromEncodedData(data);
        if (image is null)
            return null;
        if (app.Contains("spotify", StringComparison.OrdinalIgnoreCase))
            image = WithoutSpotifyFrame(image);
        var scale = (float)MaxSize / Math.Min(image.Width, image.Height);
        var info = new SKImageInfo(
            Math.Max(1, (int)(image.Width * Math.Min(1, scale))), Math.Max(1, (int)(image.Height * Math.Min(1, scale))));
        // Draw it once: decoding happens here instead of on every redraw.
        using var surface = SKSurface.Create(info);
        surface.Canvas.DrawImage(image, new SKRect(0, 0, info.Width, info.Height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        image.Dispose();
        return surface.Snapshot();
    }

    /// <summary>
    /// Spotify for Windows puts the cover into a 300×300 picture with empty sides and its logo
    /// underneath. Cut the cover out, but only if the sides really are empty.
    /// </summary>
    internal static SKImage WithoutSpotifyFrame(SKImage image)
    {
        if (image.Width != 300 || image.Height != 300)
            return image;
        using var bitmap = SKBitmap.FromImage(image);
        var edge = bitmap.GetPixel(2, 2);
        for (var y = 2; y < 298; y += 8)
        {
            foreach (var x in new[] { 2, 14, 26, 273, 285, 297 })
            {
                if (!Close(bitmap.GetPixel(x, y), edge))
                    return image;
            }
        }
        var cover = image.Subset(new SKRectI(33, 0, 267, 234));
        if (cover is null)
            return image;
        image.Dispose();
        return cover;
    }

    private static bool Close(SKColor a, SKColor b) =>
        (a.Alpha < 8 && b.Alpha < 8)
        || (Math.Abs(a.Red - b.Red) < 8 && Math.Abs(a.Green - b.Green) < 8 && Math.Abs(a.Blue - b.Blue) < 8 && Math.Abs(a.Alpha - b.Alpha) < 8);
}
