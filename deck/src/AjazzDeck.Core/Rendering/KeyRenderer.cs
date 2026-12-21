using AjazzDeck.Device;
using SkiaSharp;

namespace AjazzDeck.Core.Rendering;

/// <summary>Turns a drawing callback into a device-ready JPEG: right size, rotation and mirroring.</summary>
public static class KeyRenderer
{
    public const int JpegQuality = 90;

    public static byte[] Render(DeviceModel model, Action<KeyCanvas> draw)
    {
        var size = model.KeyImageSize;
        var info = new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);

        // Device orientation first, then the logical 144×144 → device scale.
        canvas.Translate(size / 2f, size / 2f);
        canvas.RotateDegrees((int)model.KeyImageRotation);
        canvas.Scale(model.MirrorX ? -1 : 1, model.MirrorY ? -1 : 1);
        canvas.Translate(-size / 2f, -size / 2f);
        canvas.Scale(size / KeyCanvas.Size);

        draw(new KeyCanvas(canvas));
        canvas.Flush();

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        return data.ToArray();
    }

    /// <summary>Renders at logical size into a PNG, for previews and the virtual deck.</summary>
    public static byte[] RenderPreviewPng(Action<KeyCanvas> draw, int size = 144)
    {
        using var surface = SKSurface.Create(new SKImageInfo(size, size));
        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.Scale(size / KeyCanvas.Size);
        draw(new KeyCanvas(surface.Canvas));
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
