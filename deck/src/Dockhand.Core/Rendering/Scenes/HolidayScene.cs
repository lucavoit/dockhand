using System.Diagnostics;
using Dockhand.Core.Configuration;
using SkiaSharp;

namespace Dockhand.Core.Rendering.Scenes;

/// <summary>
/// A moving picture behind all keys of the deck. Each key shows its own piece of it, with its content on top
/// and something from the season along its edge. Drawn on 476 x 310 for three by two keys with their gaps.
/// </summary>
internal abstract class HolidayScene
{
    public const int Gap = 22;
    public const float Step = KeyCanvas.Size + Gap;
    public const float Width = 3 * KeyCanvas.Size + 2 * Gap, Height = 2 * KeyCanvas.Size + Gap;

    /// <summary>The colour that content stands on, and the one around letters and icons that keeps them readable.</summary>
    public abstract SKColor Face { get; }
    public abstract SKColor Halo { get; }

    /// <summary>A moment that shows the scene well, for still pictures.</summary>
    public virtual double Still => 2.3;

    private readonly Lazy<SKImage> _back;
    private readonly Lazy<SKShader> _calm;

    protected HolidayScene()
    {
        _back = new(() =>
        {
            const float sharp = 1.5f;
            using var surface = SKSurface.Create(new SKImageInfo((int)(Width * sharp), (int)(Height * sharp)));
            surface.Canvas.Scale(sharp);
            Back(new ScenePen(surface.Canvas));
            return surface.Snapshot();
        });
        _calm = new(() =>
        {
            var light = Contrast.Luminance(Face) > 0.4;
            return SKShader.CreateRadialGradient(new SKPoint(72, 74), 86,
                [Halo.WithAlpha((byte)(light ? 153 : 143)), Halo.WithAlpha((byte)(light ? 107 : 92)), Halo.WithAlpha(0)], [0.16f, 0.7f, 1], SKShaderTileMode.Clamp);
        });
    }

    private sealed record Shrunk(float Scale, SKImage Image);

    private volatile Shrunk? _shrunk;

    /// <summary>
    /// Shrinking the picture well takes longer than all the rest of a key, so the size the deck needs is kept.
    /// The size comes from the canvas: a preview or a recording takes the large one.
    /// </summary>
    private void DrawBack(SKCanvas canvas)
    {
        var m = canvas.TotalMatrix;
        var scale = MathF.Round(MathF.Sqrt(MathF.Abs(m.ScaleX * m.ScaleY - m.SkewX * m.SkewY)), 3);
        var whole = new SKRect(0, 0, Width, Height);
        var smooth = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        if (scale is < 0.1f or > 0.8f)
        {
            canvas.DrawImage(_back.Value, whole, smooth);
            return;
        }
        if (_shrunk is not { } known || known.Scale != scale)
        {
            using var surface = SKSurface.Create(new SKImageInfo((int)MathF.Ceiling(Width * scale), (int)MathF.Ceiling(Height * scale)));
            surface.Canvas.DrawImage(_back.Value, SKRect.Create(surface.Canvas.DeviceClipBounds.Width, surface.Canvas.DeviceClipBounds.Height), smooth);
            _shrunk = known = new Shrunk(scale, surface.Snapshot());
        }
        canvas.DrawImage(known.Image, whole, new SKSamplingOptions(SKFilterMode.Linear));
    }

    /// <summary>What never moves. Drawn once.</summary>
    protected abstract void Back(ScenePen pen);

    /// <summary>What moves. <paramref name="full"/> is false when only something passing by may move.</summary>
    protected abstract void Move(ScenePen pen, double t, bool full);

    /// <summary>Along the edge of one key. <paramref name="poke"/> is 0 to 1 after a press, else -1.</summary>
    protected abstract void Trim(ScenePen pen, int key, double t, bool full, double poke);

    /// <summary>What a press sets off, on that key.</summary>
    protected abstract void Poke(ScenePen pen, int key, double p);

    /// <summary>Whether something passes by at this moment, for the calmer movement.</summary>
    public abstract bool Passes(double t);

    /// <summary>0 to 1 while something crosses the scene, else -1.</summary>
    protected static double Pass(double t, double every, double takes, double offset = 0) => (t + offset) % every / takes is < 1 and var p ? p : -1;

    protected static SKColor Mix(string a, string b, double share) => KeyCanvas.Mix(KeyCanvas.Color(a), KeyCanvas.Color(b), (float)share);

    protected static SKColor C(string hex, double alpha = 1) => ScenePen.C(hex, alpha);

    /// <summary>The scene of a built-in theme.</summary>
    public static HolidayScene? Of(string? name) => name switch
    {
        Holiday.Halloween => _halloween.Value, Holiday.Christmas => _christmas.Value, Holiday.NewYear => _newYear.Value, Holiday.Easter => _easter.Value, _ => null,
    };

    private static readonly Lazy<HolidayScene> _halloween = new(() => new HalloweenScene()), _christmas = new(() => new ChristmasScene()),
        _newYear = new(() => new NewYearScene()), _easter = new(() => new EasterScene());

    /// <summary>One finished key, on 144 x 144.</summary>
    public void Draw(SKCanvas canvas, SceneFace face, double t, double poke = -1)
    {
        var (key, content) = (face.Key, face.Content);
        var full = key.Movement == HolidaySettings.Full;
        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, KeyCanvas.Size, KeyCanvas.Size));
        var pen = new ScenePen(canvas);
        if (!face.Covered)
        {
            // On a deck with more keys the scene grows until it covers them all.
            var zoom = Math.Max((key.Columns * Step - Gap) / Width, (key.Rows * Step - Gap) / Height);
            canvas.Save();
            canvas.Translate(-(key.Key % key.Columns) * Step, -(key.Key / key.Columns) * Step);
            canvas.Scale(zoom);
            DrawBack(canvas);
            Move(pen, t, full);
            canvas.Restore();
        }
        if (content is not null && !face.Covered)
        {
            using var calm = new SKPaint { Shader = _calm.Value };
            canvas.DrawRect(0, 0, KeyCanvas.Size, KeyCanvas.Size, calm);
        }
        if (face.TrimBelow)
            Trim(pen, key.Key % 6, t, full, poke);
        if (content is not null)
            canvas.DrawPicture(content);
        if (poke is >= 0 and < 1)
            Poke(pen, key.Key % 6, poke);
        if (!face.TrimBelow)
            Trim(pen, key.Key % 6, t, full, poke);
        canvas.Restore();
    }
}

/// <summary>Which piece of which scene a key shows.</summary>
internal sealed record SceneKey(HolidayScene Scene, string Movement, int Key = 0, int Columns = 3, int Rows = 2)
{
    public bool Moves(double t) => Movement == HolidaySettings.Full || (Movement == HolidaySettings.Calm && Scene.Passes(t));
}

/// <summary>A key's content over its piece of the scene, which can be drawn at any moment without asking the action again.</summary>
internal sealed record SceneFace(SceneKey Key, SKPicture? Content, bool TrimBelow = false, bool Covered = false)
{
    public static SceneFace Of(SceneKey key, SKPicture content, KeyCanvas drawn) => new(key, content, drawn.UsesEdge, drawn.CoversScene);

    /// <summary>How long a press shows.</summary>
    public const double PokeSeconds = 1.5;

    /// <summary>All keys take their time from here, so that the scene fits together.</summary>
    public static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency % 86400;

    public bool Reacts => Key.Movement != HolidaySettings.None;

    public void Draw(SKCanvas canvas, double t, double poke = -1) => Key.Scene.Draw(canvas, this, Reacts ? t : Key.Scene.Still, poke);

    /// <summary>One moment as a picture, for movements that push whole keys around.</summary>
    public SKPicture At(double t, double poke = -1)
    {
        using var recorder = new SKPictureRecorder();
        Draw(recorder.BeginRecording(new SKRect(0, 0, KeyCanvas.Size, KeyCanvas.Size)), t, poke);
        return recorder.EndRecording();
    }
}
