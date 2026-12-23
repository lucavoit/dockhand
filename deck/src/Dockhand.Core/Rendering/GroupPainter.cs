using System.Collections.Concurrent;
using Dockhand.Core.Actions;
using Dockhand.Core.Configuration;
using SkiaSharp;

namespace Dockhand.Core.Rendering;

/// <summary>What a key says about its action on top of a group's picture.</summary>
public sealed record GroupIndicator(string Mode, string Text, string? Icon, bool Plain);

/// <summary>The live data one drawing of a group needs.</summary>
public sealed record GroupFrame(DateTime Now, IReadOnlyList<GroupMetric> Metrics, GroupTrack? Track, AnimatedImage? Picture, GroupAppFace? App = null)
{
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>The picture's frame for this moment: for a GIF, the one that is due; all groups play in step.</summary>
    public SKImage? PictureFrame { get; } = Picture?.FrameAt(Clock.Elapsed);

    private static readonly ConcurrentDictionary<string, (DateTime Stamp, AnimatedImage? Image)> Pictures = new(StringComparer.OrdinalIgnoreCase);

    public static GroupFrame Take(KeyGroup group, IGroupData? data, DateTime now, GroupAppFace? app = null) => new(
        now,
        group.Show == GroupOptions.StatsKind ? data?.Metrics() ?? [] : [],
        group.Show == GroupOptions.MediaKind ? data?.Track() : null,
        group.Show == GroupOptions.ImageKind ? LoadPicture(group.Image) : null,
        group.Show == GroupOptions.AppKind ? app : null);

    private static AnimatedImage? LoadPicture(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || IconLibrary.Contains(path) || !File.Exists(path))
            return null;
        var written = File.GetLastWriteTimeUtc(path);
        if (Pictures.TryGetValue(path, out var known) && known.Stamp == written)
            return known.Image;
        var image = AnimatedImage.Load(path);
        Pictures[path] = (written, image);
        return image;
    }

    /// <summary>Changes whenever the group would look different, so the runtime only redraws when needed.</summary>
    public string Stamp(KeyGroup group) => group.Fingerprint + "\u0001" + group.Show switch
    {
        GroupOptions.ClockKind => Now.ToString("yyyyMMddHHmm"),
        GroupOptions.StatsKind => string.Join(',', Metrics.Select(m => $"{m.Value:0}")),
        GroupOptions.MediaKind => Track is { } t
            ? $"{t.Title}|{t.Artist}|{t.Playing}|{t.Cover?.UniqueId}|{(GroupLayouts.Resolve(group.Show, group.Layout, group.Columns, group.Rows) == GroupLayouts.Side && group.Columns >= 3 ? (long)t.Position.TotalSeconds / 5 : 0)}"
            : "none",
        GroupOptions.AppKind => App is { } a ? $"{a.Title}|{a.Value}|{a.Progress:0.00}|{a.Icon}|{a.Color}|{a.Badge}" : "none",
        _ => PictureFrame is null ? "-" : $"picture{PictureFrame.UniqueId}",
    };
}

/// <summary>
/// Draws one key of a <see cref="KeyGroup"/>. Backgrounds and pictures run across the gaps between the keys, so
/// they look like one screen. Every number, word and icon sits fully inside one key with a margin from its edge,
/// so nothing is ever cut off by a gap.
/// </summary>
public static class GroupPainter
{
    private const float S = KeyCanvas.Size;
    private const float Margin = 12;
    private const float MaxWidth = S - 2 * Margin - 4;
    private static readonly SKColor Navy = KeyCanvas.Color("#1e3a8a"), Night = KeyCanvas.Color("#0f172a"),
        Panel = KeyCanvas.Color("#0b1220"), Dusk = KeyCanvas.Color("#2a1608"), Brown = KeyCanvas.Color("#4a2a0a"),
        Green = KeyCanvas.Color("#065f46"), Sky = KeyCanvas.Color("#93c5fd");

    public static void Draw(KeyCanvas c, KeyGroup g, int column, int row, GroupFrame f, GroupIndicator? indicator = null) =>
        Draw(c, g, column, row, f, indicator, background: true);

    /// <param name="background">False draws only what sits inside the key (numbers, words, icons), for tests of the margin.</param>
    internal static void Draw(KeyCanvas c, KeyGroup g, int column, int row, GroupFrame f, GroupIndicator? indicator, bool background)
    {
        var gap = Math.Clamp(g.Gap, 0, 40);
        var (sw, sh) = (g.Columns * S + (g.Columns - 1) * gap, g.Rows * S + (g.Rows - 1) * gap);
        var layout = GroupLayouts.Resolve(g.Show, g.Layout, g.Columns, g.Rows);
        var pad = indicator is { Mode: not GroupLayouts.Off } ? 30f : 0f;

        c.Canvas.Save();
        c.Canvas.Translate(-column * (S + gap), -row * (S + gap)); // the stage: all keys and the gaps as one surface
        if (background)
            Background(c, g, layout, f, sw, sh);
        c.Canvas.Restore();

        var cell = row * g.Columns + column;
        switch (g.Show)
        {
            case GroupOptions.ClockKind: ClockKeys(c, g, layout, f, cell, pad); break;
            case GroupOptions.StatsKind: StatsKeys(c, layout, f, cell, pad); break;
            case GroupOptions.MediaKind: MediaKeys(c, g, layout, f, column, row, cell, pad, background); break;
            case GroupOptions.TextKind: Words(c, g, cell, pad); break;
            case GroupOptions.AppKind: AppKeys(c, g, f, cell, pad); break;
        }
        if (indicator is { Mode: not GroupLayouts.Off })
            Indicator(c, indicator);
    }

    /// <summary>A key of a group as a PNG, for the editor's deck.</summary>
    public static byte[] Preview(KeyGroup g, int column, int row, IGroupData? data, GroupIndicator? indicator, KeyStyle? style = null, GroupAppFace? app = null) =>
        KeyRenderer.RenderPreviewPng(c => Draw(c, g, column, row, GroupFrame.Take(g, data, DateTime.Now, app), indicator), style: style);

    // ---- backgrounds ----

    private static void Background(KeyCanvas c, KeyGroup g, string? layout, GroupFrame f, float w, float h)
    {
        var canvas = c.Canvas;
        switch (g.Show)
        {
            case GroupOptions.ClockKind:
                Gradient(canvas, w, h, Navy, Night);
                break;
            case GroupOptions.TextKind:
                Gradient(canvas, w, h, Green, Night);
                break;
            case GroupOptions.StatsKind:
                canvas.Clear(Panel);
                break;
            case GroupOptions.AppKind:
                Gradient(canvas, w, h, Night, KeyCanvas.Mix(Night, AppAccent(f.App), 0.35f));
                break;
            case GroupOptions.MediaKind when layout == GroupLayouts.Cover:
                if (f.Track?.Cover is { } cover)
                {
                    canvas.Clear(SKColors.Black);
                    CoverFit(canvas, cover, w, h);
                    using var shade = new SKPaint { Color = new SKColor(0, 0, 0, 40) };
                    canvas.DrawRect(0, 0, w, h, shade);
                }
                else
                {
                    Gradient(canvas, w, h, Theme.Accent, KeyCanvas.Color("#7c2d12"));
                }
                break;
            case GroupOptions.MediaKind:
                Gradient(canvas, w, h, Dusk, Brown);
                break;
            default:
                canvas.Clear(SKColors.Black);
                if (f.PictureFrame is { } picture)
                    CoverFit(canvas, picture, w, h);
                else if (IconLibrary.Contains(g.Image))
                    c.Icon(g.Image!, w / 2, h / 2, Math.Min(w, h) * 0.8f, IconLibrary.KeyColor(g.Image) ?? Theme.Accent);
                break;
        }
    }

    private static void Gradient(SKCanvas canvas, float w, float h, SKColor from, SKColor to)
    {
        using var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, h), [from, to], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(0, 0, w, h, paint);
    }

    private static void CoverFit(SKCanvas canvas, SKImage image, float w, float h)
    {
        var scale = Math.Max(w / image.Width, h / image.Height);
        var (iw, ih) = (w / scale, h / scale);
        var source = SKRect.Create((image.Width - iw) / 2, (image.Height - ih) / 2, iw, ih);
        canvas.DrawImage(image, source, SKRect.Create(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    // ---- clock ----

    private static void ClockKeys(KeyCanvas c, KeyGroup g, string? layout, GroupFrame f, int cell, float pad)
    {
        var t = f.Now;
        var n = g.Count;
        if (n == 1)
        {
            One(c, t.ToString("HH:mm"), cell, pad, 48, FontWeight.Bold, Theme.Text);
            return;
        }
        if (layout == GroupLayouts.Digits)
        {
            var digits = t.ToString("HHmm");
            if (cell < digits.Length)
                One(c, digits[cell].ToString(), 0, pad, 112, FontWeight.Bold, Theme.Text);
            return;
        }
        if (cell == 0)
            One(c, t.ToString("HH"), 0, pad, 84, FontWeight.Bold, Theme.Text);
        else if (cell == 1)
            One(c, t.ToString("mm"), 0, pad, 84, FontWeight.Bold, Theme.Text);
        else
        {
            var (day, month) = (t.ToString("ddd"), t.ToString("d MMM"));
            string[]? lines = n switch
            {
                3 => [day, t.ToString("%d")],
                4 => cell == 2 ? [day] : [month],
                _ => (cell - 2) switch { 0 => [day], 1 => [t.ToString("%d")], 2 => [t.ToString("MMM")], _ => [t.ToString("yyyy")] },
            };
            Lines(c, lines, pad, 30, FontWeight.SemiBold, Sky);
        }
    }

    // ---- stats ----

    private static void StatsKeys(KeyCanvas c, string? layout, GroupFrame f, int cell, float pad)
    {
        if (cell >= f.Metrics.Count)
        {
            if (f.Metrics.Count == 0 && cell == 0)
                One(c, "No data", 0, pad, 20, FontWeight.SemiBold, Theme.Dim);
            return;
        }
        var m = f.Metrics[cell];
        var fraction = (float)Math.Clamp(m.Value / m.Max, 0, 1);
        var accent = fraction >= 0.85f ? Theme.Error : fraction >= 0.65f ? Theme.Warn : Theme.Ok;
        var text = m.Unit is "%" or "°" ? $"{m.Value:0}{m.Unit}" : $"{m.Value:0.#}";
        var (top, bottom) = (Margin, S - Margin - pad);
        var label = c.Fit(m.Label, MaxWidth, 15, FontWeight.SemiBold);
        c.Text(label, S / 2, bottom - 2, 15, Theme.Dim, FontWeight.SemiBold);
        var room = bottom - top - 22;
        if (layout == GroupLayouts.Bar)
        {
            c.Text(text, S / 2, top + 22, FitSize(c, text, MaxWidth, 26, FontWeight.Bold), Theme.Text, FontWeight.Bold);
            var barHeight = Math.Max(24, room - 34);
            var y = top + 34;
            c.RoundRect(S / 2 - 13, y, 26, barHeight, 8, Theme.Track);
            var filled = Math.Max(10, barHeight * fraction);
            c.RoundRect(S / 2 - 13, y + barHeight - filled, 26, filled, 8, accent);
            return;
        }
        var radius = Math.Min(40, room / 2 - 5);
        var cy = top + room / 2;
        c.Arc(S / 2, cy, radius, 0, 360, 9, Theme.Track);
        if (fraction > 0.01f)
            c.Arc(S / 2, cy, radius, -90, 360 * fraction, 9, accent);
        c.Text(text, S / 2, cy + 8, FitSize(c, text, radius * 1.55f, radius * 0.7f, FontWeight.Bold), Theme.Text, FontWeight.Bold);
    }

    // ---- media ----

    private static void MediaKeys(KeyCanvas c, KeyGroup g, string? layout, GroupFrame f, int column, int row, int cell, float pad, bool background)
    {
        var track = f.Track;
        var n = g.Count;
        if (layout == GroupLayouts.Side)
        {
            if (cell == 0)
            {
                var size = Math.Min(104, S - 2 * Margin - pad);
                var place = SKRect.Create((S - size) / 2, Margin + (S - 2 * Margin - pad - size) / 2, size, size);
                if (track?.Cover is { } cover)
                    c.Cover(cover, place, 12);
                else
                {
                    c.RoundRect(place.Left, place.Top, size, size, 12, Theme.Track);
                    c.Icon("music", S / 2, place.MidY, 44, Theme.Dim);
                }
            }
            else if (track is null)
            {
                if (cell == 1)
                    Lines(c, ["Nothing", "playing"], pad, 22, FontWeight.SemiBold, Theme.Dim);
            }
            else if (n == 2 || cell == 1)
            {
                var title = c.Wrap(track.Title, MaxWidth, 21, n == 2 ? 3 : 4, FontWeight.Bold);
                var artist = n == 2 ? c.Wrap(track.Artist, MaxWidth, 15, 2) : [];
                Stack(c, [.. title.Select(l => (l, 21f, FontWeight.Bold, Theme.Text)), .. artist.Select(l => (l, 15f, FontWeight.Regular, Sky))], pad);
            }
            else
            {
                var artist = c.Wrap(track.Artist, MaxWidth, 19, 3, FontWeight.SemiBold);
                var time = track.Length > TimeSpan.Zero ? $"{Format(track.Position)} / {Format(track.Length)}" : "";
                Stack(c, [.. artist.Select(l => (l, 19f, FontWeight.SemiBold, Sky)), .. (time.Length > 0 ? [(time, 14f, FontWeight.Regular, Theme.Dim)] : Array.Empty<(string, float, FontWeight, SKColor)>())], pad);
            }
            return;
        }

        // Full cover: the cover is the background; words sit on the bottom keys, on a shade for reading.
        if (row != g.Rows - 1)
            return;
        if (background)
        {
            using var shader = SKShader.CreateLinearGradient(new SKPoint(0, S * 0.3f), new SKPoint(0, S), [SKColors.Transparent, new SKColor(0, 0, 0, 215)], SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shader };
            c.Canvas.DrawRect(0, 0, S, S, paint);
        }
        if (track is null)
        {
            if (column == 0)
                Lines(c, ["Nothing playing"], 0, 18, FontWeight.SemiBold, Theme.Text, bottom: true);
            return;
        }
        var cols = g.Columns;
        var white = new SKColor(255, 255, 255);
        (string, float, FontWeight, SKColor)[] block = cols switch
        {
            1 => [.. c.Wrap(track.Title, MaxWidth, 19, 2, FontWeight.Bold).Select(l => (l, 19f, FontWeight.Bold, white)), .. c.Wrap(track.Artist, MaxWidth, 14, 1).Select(l => (l, 14f, FontWeight.Regular, Sky))],
            2 => column == 0
                ? [.. c.Wrap(track.Title, MaxWidth, 20, 3, FontWeight.Bold).Select(l => (l, 20f, FontWeight.Bold, white))]
                : [.. c.Wrap(track.Artist, MaxWidth, 17, 2, FontWeight.SemiBold).Select(l => (l, 17f, FontWeight.SemiBold, Sky)), .. TimeLine(track, white)],
            _ => column switch
            {
                0 => [.. c.Wrap(track.Title, MaxWidth, 20, 3, FontWeight.Bold).Select(l => (l, 20f, FontWeight.Bold, white))],
                1 => [.. c.Wrap(track.Artist, MaxWidth, 18, 3, FontWeight.SemiBold).Select(l => (l, 18f, FontWeight.SemiBold, Sky))],
                2 => track.Length > TimeSpan.Zero ? [(Format(track.Position), 20f, FontWeight.SemiBold, white), (Format(track.Length), 15f, FontWeight.Regular, Sky)] : [],
                _ => [],
            },
        };
        Stack(c, block, pad, bottom: true);
    }

    private static (string, float, FontWeight, SKColor)[] TimeLine(GroupTrack track, SKColor color) =>
        track.Length > TimeSpan.Zero ? [(Format(track.Position), 14f, FontWeight.Regular, color)] : [];

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    // ---- connected app ----

    private static SKColor AppAccent(GroupAppFace? app) => app?.Color is { } hex ? KeyCanvas.Color(hex) : Theme.Accent;

    private static void AppKeys(KeyCanvas c, KeyGroup g, GroupFrame f, int cell, float pad)
    {
        if (f.App is not { } app)
        {
            if (cell == 0)
                Lines(c, ["Connected", "app"], pad, 20, FontWeight.SemiBold, Theme.Dim);
            else if (cell == 1)
                Lines(c, ["Its action", "on key 1"], pad, 16, FontWeight.Regular, Theme.Dim);
            return;
        }
        var accent = AppAccent(app);
        var (top, bottom) = (Margin, S - Margin - pad);
        if (g.Count == 1)
        {
            var hasIcon = app.Icon is not null && c.Icon(app.Icon, S / 2, top + 14, 28, accent);
            if (app.Value is { Length: > 0 } value)
                One(c, value, 0, pad + 8, 44, FontWeight.Bold, Theme.Text);
            c.Text(c.Fit(app.Title, MaxWidth, 15, FontWeight.SemiBold), S / 2, bottom - 2, 15, Theme.Dim, FontWeight.SemiBold);
            _ = hasIcon;
            return;
        }
        switch (cell)
        {
            case 0:
                var iconSize = Math.Min(54f, bottom - top - 40);
                if (app.Icon is null || !c.Icon(app.Icon, S / 2, top + iconSize / 2 + 4, iconSize, accent))
                    c.Text(app.Title.Length > 0 ? app.Title[..1].ToUpperInvariant() : "?", S / 2, top + iconSize * 0.85f, iconSize * 0.9f, accent, FontWeight.Bold);
                var lines = c.Wrap(app.Title, MaxWidth, 15, 2, FontWeight.SemiBold);
                Stack(c, [.. lines.Select(l => (l, 15f, FontWeight.SemiBold, Theme.Text))], pad, bottom: true);
                break;
            case 1:
                if (app.Value is { Length: > 0 } text)
                    Lines(c, [.. c.Wrap(text, MaxWidth, 40, 2, FontWeight.Bold)], pad, 44, FontWeight.Bold, Theme.Text);
                else if (app.Badge is { Length: > 0 } badge)
                    One(c, badge, 0, pad, 30, FontWeight.Bold, accent);
                break;
            case 2 when app.Progress is { } progress:
                var fraction = (float)Math.Clamp(progress, 0, 1);
                var radius = Math.Min(40, (bottom - top) / 2 - 6);
                var cy = (top + bottom) / 2;
                c.Arc(S / 2, cy, radius, 0, 360, 9, Theme.Track);
                if (fraction > 0.01f)
                    c.Arc(S / 2, cy, radius, -90, 360 * fraction, 9, accent);
                var percent = $"{fraction * 100:0}%";
                c.Text(percent, S / 2, cy + 8, FitSize(c, percent, radius * 1.55f, radius * 0.7f, FontWeight.Bold), Theme.Text, FontWeight.Bold);
                break;
            case 2 when app.Badge is { Length: > 0 } badge2 && app.Value is { Length: > 0 }:
                One(c, badge2, 0, pad, 30, FontWeight.Bold, accent);
                break;
        }
    }

    // ---- text ----

    private static void Words(KeyCanvas c, KeyGroup g, int cell, float pad)
    {
        var words = (g.Text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var chunks = Chunks(words, g.Count);
        if (cell < chunks.Count)
            Lines(c, chunks[cell], pad, 34, FontWeight.Bold, Theme.Text);
    }

    /// <summary>Words handed out to the keys in reading order, as evenly as possible; never a word cut in two.</summary>
    internal static List<string[]> Chunks(string[] words, int keys)
    {
        var result = new List<string[]>();
        var used = Math.Min(keys, words.Length);
        var i = 0;
        for (var k = 0; k < used; k++)
        {
            var take = (int)Math.Ceiling((words.Length - i) / (double)(used - k));
            result.Add(words[i..(i + take)]);
            i += take;
        }
        return result;
    }

    // ---- indicator ----

    private static void Indicator(KeyCanvas c, GroupIndicator ind)
    {
        var icon = ind.Mode is GroupLayouts.IconOnly or GroupLayouts.Both && ind.Icon is not null;
        var wantsText = ind.Mode is GroupLayouts.TextOnly or GroupLayouts.Both && ind.Text.Length > 0;
        if (!icon && !wantsText)
            return;
        const float height = 24, size = 13, iconSize = 16;
        var room = S - 2 * Margin;
        var text = wantsText ? c.Fit(ind.Text, room - 16 - (icon ? iconSize + 5 : 0), size, FontWeight.SemiBold) : "";
        var textWidth = text.Length > 0 ? c.Measure(text, size, FontWeight.SemiBold) : 0;
        var content = (icon ? iconSize : 0) + (icon && text.Length > 0 ? 5 : 0) + textWidth;
        var width = Math.Min(room, content + 16);
        var (x, y) = ((S - width) / 2, S - 10 - height);
        if (!ind.Plain)
            c.RoundRect(x, y, width, height, height / 2, new SKColor(0, 0, 0, 175));
        var left = (S - content) / 2;
        var white = new SKColor(255, 255, 255);
        if (icon)
        {
            c.Icon(ind.Icon!, left + iconSize / 2, y + height / 2, iconSize, white);
            left += iconSize + (text.Length > 0 ? 5 : 0);
        }
        if (text.Length > 0)
            c.Text(text, left, y + height / 2 + size * 0.35f, size, white, FontWeight.SemiBold, SKTextAlign.Left, exactColor: true);
    }

    /// <summary>What a key says about its action on a group's picture, or null if it says nothing (off, or no action).</summary>
    public static GroupIndicator? IndicatorOf(Slot? slot, KeyGroup group, ActionRegistry registry)
    {
        var mode = slot?.Indicator ?? group.Indicator;
        if (slot is null || mode == GroupLayouts.Off || (slot.Action.Length == 0 && slot.Menu is null))
            return null;
        var registration = slot.Action.Length > 0 ? registry.Get(slot.Action) : null;
        var text = slot.Title is { Length: > 0 } title ? title : slot.Action.Length == 0 ? slot.Menu ?? "" : registration?.DisplayName ?? slot.Action;
        string? own = slot.Settings is { ValueKind: System.Text.Json.JsonValueKind.Object } settings && settings.TryGetProperty("icon", out var icon)
            && icon.ValueKind == System.Text.Json.JsonValueKind.String ? icon.GetString() : null;
        return new GroupIndicator(mode, text, slot.Action.Length == 0 ? "list" : IconFor(slot.Action, own), group.Plain);
    }

    /// <summary>An icon for an action, for the indicator; settings may name one ("icon").</summary>
    public static string? IconFor(string action, string? settingsIcon)
    {
        if (IconLibrary.Contains(settingsIcon))
            return settingsIcon;
        var id = action.ToLowerInvariant();
        string? named = id switch
        {
            "system.hotkey" or "knob.keys" => "keyboard",
            "system.text" => "type",
            "system.launch" => "app-window",
            "system.url" => "globe",
            "system.close" => "x",
            "system.screenshot" => "camera",
            "sharenot.latest" => "image",
            "sharenot.use" => "pencil",
            "sharenot.text" => "scan-text",
            "sharenot.workflow" => "workflow",
            "system.password" => "key-round",
            "system.script" => "terminal",
            "mouse.event" => "mouse-pointer",
            "media.key" => "play",
            "audio.mute" => "mic",
            "media.nowplaying" => "music",
            "media.volume" => "volume-2",
            "deck.page" => "layers",
            "info.timer" => "timer",
            "info.clock" => "clock",
            "info.stats" => "cpu",
            _ when id.StartsWith("toggl") => "timer",
            _ => null,
        };
        return named is not null && IconLibrary.Contains(named) ? named : "circle-dot";
    }

    // ---- text placing: one key, inside the margin ----

    private static float FitSize(KeyCanvas c, string text, float width, float max, FontWeight weight)
    {
        var size = max;
        while (size > 9 && c.Measure(text, size, weight) > width)
            size -= 1;
        return size;
    }

    private static void One(KeyCanvas c, string text, int _, float pad, float max, FontWeight weight, SKColor color)
    {
        var size = FitSize(c, text, MaxWidth, max, weight);
        text = c.Fit(text, MaxWidth, size, weight);
        var middle = (Margin + S - Margin - pad) / 2;
        c.Text(text, S / 2, middle + size * 0.35f, size, color, weight);
    }

    /// <summary>Lines centred in the key, all at one size that fits the widest of them.</summary>
    private static void Lines(KeyCanvas c, IReadOnlyList<string> lines, float pad, float max, FontWeight weight, SKColor color, bool bottom = false)
    {
        var area = S - 2 * Margin - pad;
        var size = max;
        foreach (var line in lines)
            size = Math.Min(size, FitSize(c, line, MaxWidth, max, weight));
        size = Math.Min(size, area / (lines.Count * 1.15f));
        Stack(c, [.. lines.Select(l => (l, size, weight, color))], pad, bottom);
    }

    private static void Stack(KeyCanvas c, IReadOnlyList<(string Text, float Size, FontWeight Weight, SKColor Color)> lines, float pad, bool bottom = false)
    {
        if (lines.Count == 0)
            return;
        var height = lines.Sum(l => l.Size * 1.15f);
        var top = bottom ? S - Margin - pad - height : Margin + (S - 2 * Margin - pad - height) / 2;
        foreach (var (text, size, weight, color) in lines)
        {
            top += size * 1.15f;
            c.Text(c.Fit(text, MaxWidth, size, weight), S / 2, top - size * 0.22f, size, color, weight, exactColor: true);
        }
    }
}
