using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>Live states, album colours and text that stays readable on both.</summary>
public sealed partial class KeyCanvas
{
    /// <summary>How long one slow pulse takes. Drawn five times a second, like key groups.</summary>
    private const double PulseSeconds = 1.6;
    internal static readonly TimeSpan PulseFrame = TimeSpan.FromMilliseconds(200);

    private SKColor _face = DefaultSurface;
    /// <summary>What text and icons stand on.</summary>
    internal SKColor Face => _face;

    private bool _adapt;   // the face isn't what the action or the user planned for
    private SKColor? _chosen; // a colour the user gave a state: the album leaves it alone
    private SKColor? _own;    // a colour the theme has nothing to add to

    /// <summary>The state this drawing shows, for a soft change to the next one.</summary>
    internal string? State { get; private set; }

    /// <summary>True if the drawing changes by itself and has to be drawn again after <see cref="PulseFrame"/>.</summary>
    internal bool Pulses { get; private set; }

    /// <summary>
    /// The background of a key in one of its states (see <see cref="LiveStateAttribute"/>), in place of
    /// <see cref="Surface"/>. False, with nothing drawn, while live states are off: draw the key as usual then.
    /// </summary>
    /// <param name="state">The state's id.</param>
    /// <param name="shown">Its colour, for the icon, and the look in use.</param>
    /// <param name="color">A colour from the action's settings. The key's own choice for the state wins over it.</param>
    /// <param name="progress">0–1 for states that know how far along they are.</param>
    /// <param name="emphasis">As for <see cref="Surface"/>, used where the state only colours the icon.</param>
    public bool Live(string state, out LiveShown shown, SKColor? color = null, float? progress = null, float emphasis = 0)
    {
        shown = default;
        if (Style?.Live is not { } live || live.States.FirstOrDefault(s => s.Id == state) is not { } preset)
            return false;
        State = state;
        var own = live.Own?.GetValueOrDefault(state);
        var chosen = own?.Color is { Length: > 0 } hex && SKColor.TryParse(hex, out var parsed) ? parsed : color;
        var tone = chosen ?? Style.Roles?.OfState(Color(preset.Color)) ?? Color(preset.Color);
        _chosen = chosen ?? (Color(preset.Color) == Theme.Warn ? tone : null);
        _own = tone; // already what it should be
        var look = own?.Look is { Length: > 0 } l ? l : preset.Look;
        if (progress is null && look is LiveLook.Edge or LiveLook.Level or LiveLook.Bar)
            look = LiveLook.Icon;
        var beat = 1f;
        if (own?.Pulse ?? preset.Pulse)
        {
            Pulses = true;
            var step = Math.Floor(Environment.TickCount64 / PulseFrame.TotalMilliseconds) * PulseFrame.TotalSeconds;
            beat = (float)(0.5 + 0.5 * Math.Cos(step * 2 * Math.PI / PulseSeconds));
        }
        shown = new LiveShown(tone, look);
        if (look == LiveLook.Fill)
        {
            _adapt = CoversScene = true;
            _halo = null;
            var under = Style.ParsedBackground ?? DefaultSurface;
            var strength = 0.75f + 0.25f * beat;
            DrawFill(tone, under, strength);
            return true;
        }
        Backdrop(tone, null, look == LiveLook.Icon ? emphasis : 0);
        var line = Contrast.Legible(tone, _face, 2.2);
        var level = Math.Clamp(progress ?? 0, 0, 1);
        switch (look)
        {
            case LiveLook.Frame:
                RoundRectOutline(5, 5, Size - 10, Size - 10, 15, 11, tone.WithAlpha(Alpha(0.4f + 0.6f * beat)));
                break;
            case LiveLook.Glow:
                Glow(tone, 0.45f + 0.55f * beat);
                break;
            case LiveLook.Level:
                Level(line, level, beat);
                break;
            case LiveLook.Edge:
                Edge(line.WithAlpha(Alpha(0.55f + 0.45f * beat)), level);
                break;
            case LiveLook.Bar:
                RoundRect(16, 11, 112, 9, 4.5f, TrackColor);
                if (level > 0)
                    RoundRect(16, 11, Math.Max(9, 112 * level), 9, 4.5f, line.WithAlpha(Alpha(0.55f + 0.45f * beat)));
                break;
        }
        UsesEdge = look is LiveLook.Frame or LiveLook.Edge or LiveLook.Bar;
        Settle();
        return true;
    }

    private static byte Alpha(float share) => (byte)(255 * Math.Clamp(share, 0, 1));

    private void DrawFill(SKColor tone, SKColor under, float strength)
    {
        switch (Preset)
        {
            case KeyStyle.Glass:
                GlassSurface(tone, Mix(under, tone, 0.4f), strength);
                _face = Mix(under, tone, 0.5f + 0.35f * strength);
                break;
            case KeyStyle.Cartoon:
                _face = Mix(tone, SKColors.White, 0.42f - 0.36f * strength);
                CartoonSurface(null, _face, 0);
                break;
            default:
                _face = Mix(under, tone, 0.25f + 0.75f * strength);
                Canvas.Clear(_face);
                break;
        }
    }

    private void Glow(SKColor tone, float share)
    {
        const float depth = 44;
        using var paint = new SKPaint();
        foreach (var (from, to) in new (SKPoint, SKPoint)[]
            { (new(0, 0), new(0, depth)), (new(0, Size), new(0, Size - depth)), (new(0, 0), new(depth, 0)), (new(Size, 0), new(Size - depth, 0)) })
        {
            using var shader = SKShader.CreateLinearGradient(from, to, [tone.WithAlpha(Alpha(share)), tone.WithAlpha(0)], SKShaderTileMode.Clamp);
            paint.Shader = shader;
            Canvas.DrawRect(0, 0, Size, Size, paint);
        }
    }

    /// <summary>Rises from the bottom like water in a glass.</summary>
    private void Level(SKColor tone, float level, float beat)
    {
        if (level <= 0)
            return;
        var height = Math.Max(4, Size * level);
        Canvas.Save();
        if (Preset != KeyStyle.Modern)
        {
            using var clip = new SKRoundRect(new SKRect(3, 3, Size - 3, Size - 3), 16);
            Canvas.ClipRoundRect(clip, antialias: true);
        }
        Rect(0, Size - height, Size, height, tone.WithAlpha(Alpha(0.5f * (0.6f + 0.4f * beat))));
        Rect(0, Size - height, Size, 4, tone);
        Canvas.Restore();
    }

    /// <summary>A line around the key that closes as time passes, starting at the top middle.</summary>
    private void Edge(SKColor tone, float level)
    {
        const float inset = 9, radius = 17, right = Size - inset, d = radius * 2;
        using var path = new SKPath();
        path.MoveTo(Center, inset);
        path.ArcTo(new SKRect(right - d, inset, right, inset + d), -90, 90, false);
        path.ArcTo(new SKRect(right - d, right - d, right, right), 0, 90, false);
        path.ArcTo(new SKRect(inset, right - d, inset + d, right), 90, 90, false);
        path.ArcTo(new SKRect(inset, inset, inset + d, inset + d), 180, 90, false);
        path.Close();
        using var track = Stroke(TrackColor, 8);
        Canvas.DrawPath(path, track);
        if (level <= 0)
            return;
        using var line = Stroke(tone, 8);
        line.StrokeCap = SKStrokeCap.Round;
        using var measure = new SKPathMeasure(path);
        using var part = new SKPath();
        if (measure.GetSegment(0, measure.Length * level, part, true))
            Canvas.DrawPath(part, line);
    }

    /// <summary>The part of a gauge that isn't filled.</summary>
    private SKColor TrackColor => Adapts ? Mix(Contrast.InkOn(_face), _face, 0.82f) : Theme.Track;

    private bool Adapts => _adapt || Style?.Adapt == true;

    /// <summary>The colour itself where the key looks as planned; otherwise one that can be read on what is behind it.</summary>
    private SKColor Adapted(SKColor color)
    {
        if (!Adapts)
            return color;
        color.ToHsv(out _, out var saturation, out _);
        return (saturation <= 20 || color.WithAlpha(255) == Ink) && Contrast.Between(color, _face) < 3 ? Contrast.InkOn(_face).WithAlpha(color.Alpha) : Contrast.Legible(color, _face);
    }

    // ---- holiday scenes ----

    private SKColor? _halo; // around text and icons, where a scene passes behind them
    private bool _settled;

    /// <summary>True if the drawing fills the key, so nothing of the scene shows behind it.</summary>
    internal bool CoversScene { get; private set; }

    /// <summary>True if the state is shown along the edge, where the scene has its decoration.</summary>
    internal bool UsesEdge { get; private set; }

    /// <summary>With a scene there is no background to draw. False if there is none.</summary>
    private bool OnScene()
    {
        if (Style?.Scene is not { Scene: { } scene })
            return false;
        _face = scene.Face;
        _adapt = true;
        _halo = scene.Halo.WithAlpha(215);
        return true;
    }

    /// <summary>Makes room at the top for the decoration: what is drawn from here on is a little smaller and lower.</summary>
    private void Settle()
    {
        if (_halo is null || _settled)
            return;
        _settled = true;
        Canvas.Translate(5, 9);
        Canvas.Scale(0.93f);
    }

    // ---- album colours ----

    /// <summary>Warnings keep their colour, and so do the colours the user gave a state.</summary>
    private SKColor Tint(SKColor accent) =>
        Style?.Album is { } album && accent != Theme.Error && accent != Theme.Warn && accent != _chosen ? Contrast.Legible(album.Icon, _face) : Role(accent);

    // ---- theme colours ----

    /// <summary>The theme's colour in place of the one an action drew with.</summary>
    internal SKColor Role(SKColor color) => Style?.Roles is not { } roles || color == _own ? color : roles.Of(color);

    /// <summary>For a drawing with a background of its own: what text and icons stand on.</summary>
    internal void StandOn(SKColor face) => _face = face;

    /// <summary>
    /// A cartoon sticker in the theme's colours. A dark sticker would swallow its outline, so on a dark
    /// theme each key takes its own accent; on a light one every second key is paler.
    /// </summary>
    private SKColor? ThemedField(SKColor? accent)
    {
        if (Preset != KeyStyle.Cartoon || Style is not { Roles: { OwnField: false } roles, ParsedBackground: { } background })
            return null;
        return Contrast.Luminance(background) < 0.2 ? Mix(Role(accent ?? Theme.Accent), background, 0.12f)
            : roles.Key % 2 == 1 ? Mix(background, SKColors.White, 0.55f) : background;
    }

    private bool AlbumSurface(float emphasis)
    {
        if (Style?.Album is not { } album || album.Strength == AlbumSettings.Icons || emphasis > 0)
            return false;
        _adapt = true;
        if (album.Strength == AlbumSettings.Cover)
        {
            Canvas.Clear(SKColors.Black);
            Spread(album.Cover, album.Column, album.Row, album.Columns, album.Rows);
            Canvas.DrawColor(new SKColor(7, 8, 12, 140), SKBlendMode.SrcOver); // keeps words readable on any cover
            _face = new SKColor(0x20, 0x21, 0x26);
            return true;
        }
        var light = Style.ParsedBackground is { } own && Contrast.Luminance(own) > 0.4;
        DrawSurface(album.Colors.Support, album.Field(light), null, 0);
        return true;
    }

    /// <summary>The colour that text and icons mostly stand on.</summary>
    private SKColor FaceOf(SKColor? accent, SKColor? background, float emphasis) => Preset switch
    {
        KeyStyle.Glass => Mix(background ?? new SKColor(0x0B, 0x0D, 0x18), accent ?? new SKColor(0x8B, 0x5C, 0xF6), 0.3f + 0.2f * emphasis),
        KeyStyle.Cartoon => background ?? (accent is { } a ? Mix(a, SKColors.White, 0.5f - 0.3f * emphasis) : new SKColor(0xFF, 0xF1, 0xC9)),
        _ => emphasis > 0 && accent is { } c ? Mix(background ?? DefaultSurface, c, 0.18f + 0.2f * emphasis) : background ?? DefaultSurface,
    };
}
