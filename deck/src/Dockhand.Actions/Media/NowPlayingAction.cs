using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Dockhand.Actions.Desktop;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.Media;

public sealed class NowPlayingSettings
{
    [Description("How the song looks. bars moves on its own; it doesn't listen to the sound.")]
    [Choices("title", "cover", "progress", "ring", "vinyl", "card", "blur", "ticker", "bars", "text")]
    public string Look { get; set; } = "title";

    [Description("What a press opens: a program, or a link such as spotify:. Its logo shows while nothing plays.")]
    public string App { get; set; } = "spotify:";

    [Description("Show only what this app plays. Off: whatever is playing on the PC.")]
    public bool OnlyThisApp { get; set; } = true;

    [Description("What a press does.")]
    [Choices("open", "playPause", "next")]
    public string Press { get; set; } = "open";

    [Description("Keep showing a paused song instead of the logo.")]
    public bool ShowPaused { get; set; }

    [Description("Logo while nothing plays. Empty: the app's own, if Dockhand knows it.")]
    [Icon]
    public string? Icon { get; set; }

    [Description("Text under the logo. Empty: only the logo.")]
    public string? Label { get; set; }

    [Description("Accent colour as #rrggbb. Empty: the app's colour.")]
    [Color]
    public string? Color { get; set; }
}

/// <summary>
/// media.nowPlaying: opens a music app like a launch key, and shows what is playing in one of
/// several looks; the app's logo when nothing is.
/// </summary>
public sealed class NowPlayingAction(NowPlayingService media) : DeckAction<NowPlayingSettings>
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(100);
    private static readonly SKColor Faded = new(0xD6, 0xDA, 0xE2);

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();
    private Timer? _timer;
    private TimeSpan _interval = Timeout.InfiniteTimeSpan;
    private MediaTrack? _track;
    private IReadOnlyList<string>? _apps;

    /// <summary>For tests and previews: a fixed moment of the animation.</summary>
    internal TimeSpan? Moment { get; init; }

    private TimeSpan Now => Moment ?? _clock.Elapsed;

    /// <summary>Song images are never cached: an old song must not show up at the next start.</summary>
    public override bool IsAnimated => _track is not null;

    public override Task OnAppearAsync()
    {
        lock (_gate)
            _timer = new Timer(_ => Redraw());
        _apps = SessionNames(Settings, LinkProgram);
        media.Changed += OnChanged;
        _ = media.EnsureStartedAsync();
        OnChanged();
        return Task.CompletedTask;
    }

    public override Task OnDisappearAsync()
    {
        media.Changed -= OnChanged;
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Names the app can have in a media session, or null to follow any app. A link such as spotify:
    /// may open another program (Spotifast registers itself for it), so that one counts too.
    /// </summary>
    internal static IReadOnlyList<string>? SessionNames(NowPlayingSettings settings, Func<string, string?> linkProgram)
    {
        if (!settings.OnlyThisApp || settings.App.StartsWith("http", StringComparison.OrdinalIgnoreCase) || AppName(settings.App) is not { } name)
            return null;
        var isLink = settings.App.IndexOf(':') > 1 && !settings.App.Contains('\\');
        return isLink && AppName(linkProgram(name) ?? "") is { } program ? [name, program] : [name];
    }

    /// <summary>The program Windows opens a kind of link with, or null.</summary>
    internal static string? LinkProgram(string scheme)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var path = new char[1024];
        var length = path.Length;
        return AssocQueryStringW(0, 2 /* ASSOCSTR_EXECUTABLE */, scheme, "open", path, ref length) == 0 && length > 1
            ? new string(path, 0, length - 1) : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryStringW(int flags, int what, string assoc, string? extra, [Out] char[] result, ref int length);

    /// <summary>"spotify:" and "C:\…\Spotify.exe" → "Spotify"; null if there is no name in it.</summary>
    internal static string? AppName(string app)
    {
        app = app.Trim().Trim('"');
        var colon = app.IndexOf(':');
        var name = colon > 1 && !app.Contains('\\') ? app[..colon] : app[(app.LastIndexOfAny(['\\', '/']) + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        return name.Length > 0 ? name : null;
    }

    private void OnChanged()
    {
        var track = media.Find(_apps);
        _track = track is { Playing: false } && !Settings.ShowPaused ? null : track;
        // Only redraw on a timer while the look moves.
        var interval = _track is not { Playing: true } ? Timeout.InfiniteTimeSpan
            : Settings.Look is "vinyl" or "ticker" or "bars" ? Frame
            : Settings.Look is "progress" or "ring" or "text" && _track.Length > TimeSpan.Zero ? TimeSpan.FromSeconds(1)
            : Timeout.InfiniteTimeSpan;
        lock (_gate)
        {
            if (interval != _interval)
            {
                _interval = interval;
                _timer?.Change(interval, interval);
            }
        }
        Redraw();
    }

    public override Task OnKeyDownAsync()
    {
        switch (Settings.Press)
        {
            case "playPause":
                WindowsInput.Tap(WindowsInput.MediaPlayPause);
                break;
            case "next":
                WindowsInput.Tap(WindowsInput.MediaNext);
                break;
            default:
                using (Process.Start(LaunchAction.StartInfo(new LaunchSettings { Path = Settings.App })))
                {
                }
                break;
        }
        return Task.CompletedTask;
    }

    // ---- drawing ----

    private string? Logo
    {
        get
        {
            if (!string.IsNullOrEmpty(Settings.Icon))
                return Settings.Icon;
            var name = AppName(Settings.App)?.ToLowerInvariant().Replace(" ", "");
            var brand = "brand:" + (name == "spotifast" ? "spotify" : name); // a Spotify client without a logo in the set
            return IconLibrary.Contains(brand) ? brand : null;
        }
    }

    private SKColor Accent => Settings.Color is { Length: > 0 } c ? KeyCanvas.Color(c) : IconLibrary.KeyColor(Logo) ?? KeyCanvas.Color("#1db954");

    public override void RenderPlaceholder(KeyCanvas canvas) => DrawLogo(canvas);

    public override void Render(KeyCanvas canvas)
    {
        if (_track is { } track)
            Draw(canvas, track);
        else
            DrawLogo(canvas);
    }

    private void DrawLogo(KeyCanvas g)
    {
        var accent = Accent;
        g.Surface(accent);
        var label = Settings.Label ?? Title ?? "";
        var logo = Logo;
        if (IconLibrary.Contains(logo))
            g.IconAndLabel((x, y, size) => g.Icon(logo!, x, y, size, accent), label, Theme.Text);
        else if (AnimatedImage.Load(logo) is { } image)
            g.IconAndLabel((x, y, size) => g.Image(image.Frames[0], x - size / 2, y - size / 2, size), label, Theme.Text);
        else
            g.IconAndLabel((x, y, size) => g.Icon("music", x, y, size, accent), label, Theme.Text);
    }

    internal void Draw(KeyCanvas g, MediaTrack track)
    {
        switch (Settings.Look)
        {
            case "cover": DrawCover(g, track); break;
            case "progress": DrawProgress(g, track); break;
            case "ring": DrawRing(g, track); break;
            case "vinyl": DrawVinyl(g, track); break;
            case "card": DrawCard(g, track); break;
            case "blur": DrawBlur(g, track); break;
            case "ticker": DrawTicker(g, track); break;
            case "bars": DrawBars(g, track); break;
            case "text": DrawText(g, track); break;
            default: DrawTitle(g, track); break;
        }
        if (!track.Playing)
            PauseBadge(g);
    }

    private static void PauseBadge(KeyCanvas g)
    {
        g.Circle(121, 23, 14, SKColors.Black.WithAlpha(190));
        g.RoundRect(115, 16.5f, 4.5f, 13, 1.5f, SKColors.White);
        g.RoundRect(122.5f, 16.5f, 4.5f, 13, 1.5f, SKColors.White);
    }

    /// <summary>The cover as the whole key; without one, the key's normal background with a note on it.</summary>
    private void Backdrop(KeyCanvas g, MediaTrack track, float shade)
    {
        if (track.Cover is { } cover)
        {
            g.Photo(cover, shade);
            return;
        }
        g.Surface(Accent, emphasis: 0.5f);
        g.Icon("music", KeyCanvas.Center, shade > 0 ? 38 : KeyCanvas.Center, shade > 0 ? 44 : 84, Accent);
    }

    /// <summary>Text on a photo is always light; on the key's own background it follows the style.</summary>
    private static void Line(KeyCanvas g, MediaTrack track, string text, float y, float size, SKColor color, FontWeight weight, float width = 128) =>
        g.Text(g.Fit(text, width, size, weight), KeyCanvas.Center, y, size, color, weight, exactColor: track.Cover is not null);

    private void DrawCover(KeyCanvas g, MediaTrack track)
    {
        Backdrop(g, track, shade: 0);
    }

    private void DrawTitle(KeyCanvas g, MediaTrack track)
    {
        Backdrop(g, track, shade: 1);
        BottomTitle(g, track, track.Artist.Length > 0 ? 109 : 128);
        Line(g, track, track.Artist, 129, 16, Faded, FontWeight.SemiBold);
    }

    /// <summary>The title in one or two lines, the last one at a baseline.</summary>
    private static void BottomTitle(KeyCanvas g, MediaTrack track, float baseline)
    {
        const float size = 19, lineHeight = 21;
        var lines = g.Wrap(track.Title, 128, size, 2, FontWeight.Bold);
        for (var i = 0; i < lines.Count; i++)
            Line(g, track, lines[i], baseline - (lines.Count - 1 - i) * lineHeight * g.LineScale, size, SKColors.White, FontWeight.Bold);
    }

    /// <summary>Secondary text; the usual grey is too weak on glass.</summary>
    private static SKColor Soft(KeyCanvas g) => g.Preset == KeyStyle.Glass ? Faded : Theme.Dim;

    private void DrawProgress(KeyCanvas g, MediaTrack track)
    {
        Backdrop(g, track, shade: 1);
        BottomTitle(g, track, track.Progress is null ? 128 : 113);
        Bar(g, track, 123, track.Cover is null && g.Preset == KeyStyle.Cartoon ? KeyCanvas.Ink.WithAlpha(60) : SKColors.White.WithAlpha(90));
    }

    private void Bar(KeyCanvas g, MediaTrack track, float y, SKColor rail)
    {
        const float x = 12, width = KeyCanvas.Size - 24, height = 6;
        if (track.Progress is not { } progress)
            return;
        g.RoundRect(x, y, width, height, height / 2, rail);
        g.RoundRect(x, y, Math.Max(height, width * progress), height, height / 2, Accent);
    }

    private void DrawRing(KeyCanvas g, MediaTrack track)
    {
        g.Surface(Accent);
        const float r = 60;
        RoundCover(g, track, 50);
        var rail = g.Preset == KeyStyle.Cartoon ? KeyCanvas.Ink : SKColors.White.WithAlpha(50);
        g.Arc(KeyCanvas.Center, KeyCanvas.Center, r, 0, 359.9f, g.Preset == KeyStyle.Cartoon ? 11 : 7, rail);
        var fill = g.Preset == KeyStyle.Cartoon ? KeyCanvas.Mix(Accent, SKColors.White, 0.35f) : Accent;
        if (track.Progress is { } progress)
            g.Arc(KeyCanvas.Center, KeyCanvas.Center, r, -90, Math.Max(0.5f, 359.9f * progress), g.Preset == KeyStyle.Cartoon ? 5 : 7, fill);
    }

    private void RoundCover(KeyCanvas g, MediaTrack track, float r)
    {
        if (track.Cover is { } cover)
        {
            g.Cover(cover, SKRect.Create(KeyCanvas.Center - r, KeyCanvas.Center - r, 2 * r, 2 * r), r);
            return;
        }
        g.Circle(KeyCanvas.Center, KeyCanvas.Center, r, Accent);
        g.Glyph("play", KeyCanvas.Center, KeyCanvas.Center, r, SKColors.White);
    }

    private void DrawVinyl(KeyCanvas g, MediaTrack track)
    {
        g.Surface(Accent, emphasis: 0.4f);
        const float c = KeyCanvas.Center;
        g.Circle(c, c, 65, new SKColor(0x10, 0x10, 0x14));
        foreach (var groove in new[] { 60f, 54f, 48f, 42f })
            g.Arc(c, c, groove, 0, 359.9f, 1, SKColors.White.WithAlpha(28));
        // Light on the record stays where it is while the label turns.
        g.Arc(c, c, 51, -65, 34, 22, SKColors.White.WithAlpha(26));
        g.Arc(c, c, 51, 115, 34, 22, SKColors.White.WithAlpha(26));
        g.Canvas.Save();
        g.Canvas.RotateDegrees((float)(Now.TotalSeconds * 45 % 360), c, c);
        RoundCover(g, track, 35);
        g.Canvas.Restore();
        g.Circle(c, c, 5, new SKColor(0x10, 0x10, 0x14));
    }

    private void DrawCard(KeyCanvas g, MediaTrack track)
    {
        g.Surface(Accent);
        const float size = 76;
        var area = SKRect.Create(KeyCanvas.Center - size / 2, 10, size, size);
        if (track.Cover is { } cover)
            g.Cover(cover, area, 10);
        else
            g.Icon("music", KeyCanvas.Center, area.MidY, 60, Accent);
        if (g.Preset == KeyStyle.Cartoon && track.Cover is not null)
            g.RoundRectOutline(area.Left, area.Top, size, size, 10, 3.5f, KeyCanvas.Ink);
        g.Text(g.Fit(track.Title, 126, 19, FontWeight.Bold), KeyCanvas.Center, 111, 19, Theme.Text, FontWeight.Bold);
        g.Text(g.Fit(track.Artist, 126, 15, FontWeight.SemiBold), KeyCanvas.Center, 131, 15, Soft(g), FontWeight.SemiBold);
    }

    private void DrawBlur(KeyCanvas g, MediaTrack track)
    {
        if (track.Cover is { } cover)
        {
            using var paint = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(16, 16, SKShaderTileMode.Clamp) };
            g.Photo(cover, paint: paint);
            g.Rect(-4, -4, KeyCanvas.Size + 8, KeyCanvas.Size + 8, SKColors.Black.WithAlpha(105));
            if (g.Preset == KeyStyle.Cartoon)
                g.RoundRectOutline(0, 0, KeyCanvas.Size - 0.2f, KeyCanvas.Size - 0.2f, 19, 4.2f, KeyCanvas.Ink);
        }
        else
        {
            g.Surface(Accent, emphasis: 0.5f);
        }
        TitleLines(g, track, middle: 60);
        Line(g, track, track.Artist, 124, 16, Faded, FontWeight.SemiBold, 122);
    }

    /// <summary>The title in up to three large lines around a middle height.</summary>
    private static void TitleLines(KeyCanvas g, MediaTrack track, float middle, bool onPhoto = true)
    {
        const float size = 23, lineHeight = 27;
        var scale = g.LineScale;
        var lines = g.Wrap(track.Title, 122, size, 3, FontWeight.Bold);
        var y = middle - (lines.Count - 1) * lineHeight * scale / 2 + size * 0.35f;
        foreach (var line in lines)
        {
            g.Text(g.Fit(line, 128, size, FontWeight.Bold), KeyCanvas.Center, y, size, SKColors.White, FontWeight.Bold,
                exactColor: onPhoto && track.Cover is not null);
            y += lineHeight * scale;
        }
    }

    private void DrawTicker(KeyCanvas g, MediaTrack track)
    {
        Backdrop(g, track, shade: 1);
        var text = track.Artist.Length > 0 ? $"{track.Title}  ·  {track.Artist}" : track.Title;
        const float size = 30, y = 122;
        var width = g.Measure(text, size, FontWeight.Bold);
        if (width <= 128)
        {
            Line(g, track, text, y, size, SKColors.White, FontWeight.Bold);
            return;
        }
        var step = width + 48;
        var x = 10 - (float)(Now.TotalSeconds * 40 % step);
        g.Canvas.Save();
        g.Canvas.ClipRect(new SKRect(4, 0, KeyCanvas.Size - 4, KeyCanvas.Size));
        for (; x < KeyCanvas.Size; x += step)
            g.Text(text, x, y, size, SKColors.White, FontWeight.Bold, SKTextAlign.Left, exactColor: track.Cover is not null);
        g.Canvas.Restore();
    }

    private void DrawBars(KeyCanvas g, MediaTrack track)
    {
        g.Surface(Accent);
        var color = g.IconColor(Accent);
        const int count = 7;
        const float width = 11, gap = 6, floor = 88, tall = 70;
        var left = KeyCanvas.Center - (count * width + (count - 1) * gap) / 2;
        var t = Now.TotalSeconds;
        for (var i = 0; i < count; i++)
        {
            // Two sines per bar at unrelated speeds look random enough and need no state.
            var level = track.Playing ? 0.5 + 0.3 * Math.Sin(t * (3.1 + i * 0.7) + i * 1.9) + 0.2 * Math.Sin(t * (5.3 - i * 0.4) + i) : 0.12;
            var h = Math.Max(width, (float)(tall * level));
            g.RoundRect(left + i * (width + gap), floor - h, width, h, width / 2, color);
        }
        g.Text(g.Fit(track.Title, 126, 19, FontWeight.Bold), KeyCanvas.Center, 112, 19, Theme.Text, FontWeight.Bold);
        g.Text(g.Fit(track.Artist, 126, 15, FontWeight.SemiBold), KeyCanvas.Center, 131, 15, Soft(g), FontWeight.SemiBold);
    }

    private void DrawText(KeyCanvas g, MediaTrack track)
    {
        g.Surface(Accent);
        TitleLines(g, track, middle: 48, onPhoto: false);
        g.Text(g.Fit(track.Artist, 126, 16, FontWeight.SemiBold), KeyCanvas.Center, 111, 16, Soft(g), FontWeight.SemiBold);
        Bar(g, track, 124, g.Preset == KeyStyle.Cartoon ? KeyCanvas.Ink.WithAlpha(60) : SKColors.White.WithAlpha(50));
    }
}
