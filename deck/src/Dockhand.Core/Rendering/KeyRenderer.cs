using Dockhand.Core.Rendering.Scenes;
using Dockhand.Device;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>Turns a drawing callback into a device-ready JPEG: right size, rotation and mirroring.</summary>
public static class KeyRenderer
{
    public const int JpegQuality = 90;

    public static byte[] Render(DeviceModel model, Action<KeyCanvas> draw, KeyStyle? style = null)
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

        draw(new KeyCanvas(canvas, style));
        canvas.Flush();

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        return data.ToArray();
    }

    /// <summary>
    /// Runs the drawing once and keeps it, so the same picture can be scaled, cut and moved
    /// (animations) and drawn for both the device and the preview.
    /// </summary>
    /// <remarks>With a scene in the style this is only what goes on top of it: see <see cref="SceneFace.Of"/>.</remarks>
    internal static SKPicture Record(Action<KeyCanvas> draw, KeyStyle? style, out KeyCanvas drawn)
    {
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, KeyCanvas.Size, KeyCanvas.Size));
        if (style?.Scene is null)
            canvas.Clear(SKColors.Black); // else what is left open shows the scene
        drawn = new KeyCanvas(canvas, style);
        draw(drawn);
        return recorder.EndRecording();
    }

    /// <summary>A picture that was made for the device, upright again.</summary>
    internal static SKPicture? FromDevice(DeviceModel model, byte[] jpeg)
    {
        using var image = SKImage.FromEncodedData(jpeg);
        if (image is null)
            return null;
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, KeyCanvas.Size, KeyCanvas.Size));
        // The inverse of the steps in Render, in reverse order.
        canvas.Translate(KeyCanvas.Center, KeyCanvas.Center);
        canvas.Scale(model.MirrorX ? -1 : 1, model.MirrorY ? -1 : 1);
        canvas.RotateDegrees(-(int)model.KeyImageRotation);
        canvas.DrawImage(image, new SKRect(-KeyCanvas.Center, -KeyCanvas.Center, KeyCanvas.Center, KeyCanvas.Center), new SKSamplingOptions(SKFilterMode.Linear));
        return recorder.EndRecording();
    }

    /// <summary>A key over its piece of a scene at one moment, as a PNG.</summary>
    internal static byte[] RenderPreviewPng(SceneFace face, double t, double poke = -1) =>
        RenderPreviewPng(c => face.Draw(c.Canvas, t, poke));

    /// <summary>Renders at logical size into a PNG, for previews and the virtual deck.</summary>
    public static byte[] RenderPreviewPng(Action<KeyCanvas> draw, int size = 144, KeyStyle? style = null)
    {
        using var surface = SKSurface.Create(new SKImageInfo(size, size));
        surface.Canvas.Clear(SKColors.Black);
        surface.Canvas.Scale(size / KeyCanvas.Size);
        if (style?.Scene is { } scene)
        {
            using var content = Record(draw, style, out var drawn);
            SceneFace.Of(scene, content, drawn).Draw(surface.Canvas, scene.Scene.Still);
        }
        else
        {
            draw(new KeyCanvas(surface.Canvas, style));
        }
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
