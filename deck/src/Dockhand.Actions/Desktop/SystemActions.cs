using System.ComponentModel;
using System.Diagnostics;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.Desktop;

/// <summary>Common look for simple built-in keys: an optional icon file, a label and an accent colour.</summary>
public class LabelSettings
{
    /// <summary>Text on the key; falls back to the slot's "title".</summary>
    [Description("The text on the key.")]
    public string? Label { get; set; }

    /// <summary>Accent colour as #rrggbb.</summary>
    [Description("Without one, the key uses its usual color.")]
    [Color]
    public string? Color { get; set; }

    /// <summary>A built-in icon name ("mic") or a PNG/JPEG/GIF file. Files keep their colours unless Color is set.</summary>
    [Description("A built-in icon or your own picture. A picture keeps its colors unless you set one above.")]
    [Icon]
    public string? Icon { get; set; }
}

public abstract class LabelledAction<TSettings> : DeckAction<TSettings> where TSettings : LabelSettings, new()
{
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private bool _animating;

    protected virtual string DefaultLabel => "";

    /// <summary>Line icon drawn above the label when no icon file is set (see <see cref="KeyCanvas.Glyph"/>).</summary>
    protected virtual string? Glyph => null;

    /// <summary>Built-in icon (<see cref="IconLibrary"/>) used when the profile sets none; wins over <see cref="Glyph"/>.</summary>
    protected virtual string? DefaultIcon => null;

    /// <summary>Colour of the glow, pill and glyph when the profile sets no <c>color</c>.</summary>
    protected virtual SKColor DefaultAccent => Theme.Accent;

    public override void RenderPlaceholder(KeyCanvas canvas) => Render(canvas);

    public override bool IsAnimated => _animating;

    /// <summary>Starts the GIF animation, if the icon is one. Overrides must call the base.</summary>
    public override Task OnAppearAsync()
    {
        if (!IconLibrary.Contains(Settings.Icon) && AnimatedImage.Load(Settings.Icon) is { IsAnimated: true } gif)
        {
            _animating = true;
            _clock.Restart();
            RedrawEvery(gif.FrameInterval);
        }
        return Task.CompletedTask;
    }

    public override ActionFace Face
    {
        get
        {
            var accent = Settings.Color is { } c ? KeyCanvas.Color(c) : IconLibrary.KeyColor(Settings.Icon) ?? DefaultAccent;
            var builtIn = IconLibrary.Contains(Settings.Icon) ? Settings.Icon
                : string.IsNullOrEmpty(Settings.Icon) && IconLibrary.Contains(DefaultIcon) ? DefaultIcon : null;
            var image = builtIn is null ? LoadIcon() : null;
            Action<KeyCanvas, float, float, float>? icon =
                image is not null ? (canvas, x, y, size) => canvas.Image(image, x - size / 2, y - size / 2, size, Settings.Color is null ? null : canvas.IconColor(accent))
                : builtIn is not null ? (canvas, x, y, size) => canvas.Icon(builtIn, x, y, size, accent)
                : Glyph is { } glyph ? (canvas, x, y, size) => canvas.Glyph(glyph, x, y, size, accent)
                : null;
            return new ActionFace(Settings.Label ?? Title ?? DefaultLabel, accent, icon);
        }
    }

    public override void Render(KeyCanvas canvas)
    {
        var (label, accent, icon) = Face;
        canvas.Surface(accent);
        if (icon is not null)
        {
            canvas.IconAndLabel((x, y, size) => icon(canvas, x, y, size), label, Theme.Text);
            return;
        }
        var lines = canvas.Wrap(label, KeyCanvas.Size - 20, 25, 3, FontWeight.Bold).Count;
        canvas.TextBlock(label, 86 - (lines - 1) * 13, 25, Theme.Text, 3, 27, FontWeight.Bold);
    }

    private SKImage? LoadIcon() => AnimatedImage.Load(Settings.Icon)?.FrameAt(_clock.Elapsed);
}

public sealed class HotkeySettings : LabelSettings
{
    /// <summary>"Ctrl+Shift+M", "Win+D", "F13". Several chords run in sequence.</summary>
    [DisplayName("Shortcut")]
    [Format(SettingFormat.Shortcut)]
    public List<string> Keys { get; set; } = [];

    [DisplayName("Pause between shortcuts")]
    [Description("In milliseconds. 1000 is one second.")]
    [Advanced]
    public int DelayMs { get; set; } = 30;

    [DisplayName("Works in games")]
    [Description("Turn this on if a game ignores the shortcut.")]
    [Advanced]
    public bool Hardware { get; set; }
}

/// <summary>system.hotkey: sends one or more key chords to the focused window.</summary>
public sealed class HotkeyAction : LabelledAction<HotkeySettings>
{
    protected override string? Glyph => "keyboard";

    protected override string DefaultLabel => string.Join(" ", Settings.Keys);

    public override async Task OnKeyDownAsync()
    {
        for (var i = 0; i < Settings.Keys.Count; i++)
        {
            if (i > 0)
                await Task.Delay(Settings.DelayMs);
            WindowsInput.SendChord(WindowsInput.ParseChord(Settings.Keys[i]), Settings.Hardware);
        }
    }
}

public sealed class TypeTextSettings : LabelSettings
{
    [Multiline]
    public string Text { get; set; } = "";
}

/// <summary>system.text: types a snippet, independent of keyboard layout.</summary>
public sealed class TypeTextAction : LabelledAction<TypeTextSettings>
{
    protected override string DefaultLabel => "Type";
    protected override string? Glyph => "text";
    protected override SKColor DefaultAccent => KeyCanvas.Color("#f472b6");
    public override Task OnKeyDownAsync()
    {
        WindowsInput.Type(Settings.Text);
        return Task.CompletedTask;
    }
}

public sealed class LaunchSettings : LabelSettings
{
    /// <summary>Program, document, folder or URL.</summary>
    [DisplayName("Open")]
    [Description("A program, document or folder.")]
    [Format(SettingFormat.File)]
    public string Path { get; set; } = "";

    [Description("Words passed to the program when it starts, one per line.")]
    [Advanced]
    public List<string> Arguments { get; set; } = [];

    [DisplayName("Start in folder")]
    [Format(SettingFormat.Folder)]
    [Advanced]
    public string? WorkingDirectory { get; set; }

    /// <summary>Run without a window (scripts). Only applies to programs.</summary>
    [DisplayName("Without a window")]
    [Description("For scripts that work in the background.")]
    [Advanced]
    public bool Hidden { get; set; }

    /// <summary>Websites only: open in this browser instead of the default one.</summary>
    [HiddenSetting] // only for websites, which have a form of their own
    public string? Browser { get; set; }
}

/// <summary>The settings of a website key. The profile keeps the address as "path", as it always has.</summary>
public sealed class WebsiteSettings : LabelSettings
{
    [DisplayName("Address")]
    [Description("For example https://github.com")]
    public string Path { get; set; } = "";

    /// <summary>Open in this browser instead of the default one.</summary>
    [Description("Default is the one Windows uses.")]
    [Choices("chrome", "msedge", "firefox", "brave", "opera")]
    public string? Browser { get; set; }
}

/// <summary>system.url: opens a website.</summary>
public sealed class WebsiteAction : LabelledAction<WebsiteSettings>
{
    protected override string DefaultLabel => Uri.TryCreate(Address(Settings.Path), UriKind.Absolute, out var uri) && uri.Host.Length > 0
        ? uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host : "Website";
    protected override string? DefaultIcon => "globe";
    protected override SKColor DefaultAccent => KeyCanvas.Color("#38bdf8");

    public override Task OnKeyDownAsync()
    {
        using var _ = Process.Start(LaunchAction.StartInfo(new LaunchSettings { Path = Address(Settings.Path), Browser = Settings.Browser }));
        return Task.CompletedTask;
    }

    /// <summary>"github.com" means the website, not a file of that name.</summary>
    public static string Address(string typed)
    {
        var address = typed.Trim();
        var colon = address.IndexOf(':', StringComparison.Ordinal);
        // "mailto:me" and "https://x" say how to open them; "localhost:3000" only has a port.
        if (address.Length == 0 || (colon > 0 && !(colon + 1 < address.Length && char.IsAsciiDigit(address[colon + 1]))))
            return address;
        var local = address.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || address.StartsWith("127.", StringComparison.Ordinal);
        return (local ? "http://" : "https://") + address;
    }
}

/// <summary>system.launch: opens a program, file, folder or URL.</summary>
public sealed class LaunchAction : LabelledAction<LaunchSettings>
{
    protected override string DefaultLabel => Path.GetFileNameWithoutExtension(Settings.Path);
    protected override string? DefaultIcon => Settings.Path.Contains("://", StringComparison.Ordinal) ? "globe" : "app-window";
    protected override SKColor DefaultAccent => KeyCanvas.Color("#34d399");

    public override Task OnKeyDownAsync()
    {
        using var _ = Process.Start(StartInfo(Settings));
        return Task.CompletedTask;
    }

    /// <summary>What <see cref="OnKeyDownAsync"/> starts; a website with a browser set opens in that browser.</summary>
    public static ProcessStartInfo StartInfo(LaunchSettings settings)
    {
        if (settings.Path.Contains("://", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(settings.Browser))
            return new ProcessStartInfo(settings.Browser) { UseShellExecute = true, ArgumentList = { settings.Path } };
        var info = new ProcessStartInfo(settings.Path)
        {
            UseShellExecute = !settings.Hidden,
            CreateNoWindow = settings.Hidden,
            WorkingDirectory = settings.WorkingDirectory ?? "",
        };
        foreach (var arg in settings.Arguments)
            info.ArgumentList.Add(arg);
        return info;
    }
}

public sealed class MediaSettings : LabelSettings
{
    /// <summary>playPause, next, previous, stop, mute, volumeUp, volumeDown.</summary>
    [Choices("playPause", "next", "previous", "stop", "mute", "volumeUp", "volumeDown")]
    public string Key { get; set; } = "playPause";
}

/// <summary>media.key: a media or volume key. Play/pause shows whether something plays.</summary>
[LiveState("playing", "Playing", "#34d399")]
[LiveState("paused", "Paused", "#38bdf8")]
public sealed class MediaKeyAction(Media.NowPlayingService media) : LabelledAction<MediaSettings>, IMusicKey
{
    private bool IsPlayPause => Settings.Key is not ("next" or "previous" or "stop" or "mute" or "volumeUp" or "volumeDown");

    public override async Task OnAppearAsync()
    {
        await base.OnAppearAsync();
        media.Changed += Redraw;
        await media.EnsureStartedAsync();
        Redraw();
    }

    public override Task OnDisappearAsync()
    {
        media.Changed -= Redraw;
        return base.OnDisappearAsync();
    }

    public override void Render(KeyCanvas canvas)
    {
        var playing = media.Find(null)?.Playing;
        if (!IsPlayPause || playing is not { } plays || !string.IsNullOrEmpty(Settings.Icon)
            || !canvas.Live(plays ? "playing" : "paused", out var live, Settings.Color is { } c ? KeyCanvas.Color(c) : null))
        {
            base.Render(canvas);
            return;
        }
        canvas.IconAndLabel((x, y, size) => canvas.Icon(plays ? "pause" : "play", x, y, size, live.Color), Settings.Label ?? Title ?? (plays ? "Pause" : "Play"), Theme.Text);
    }

    protected override string DefaultLabel => Settings.Key switch
    {
        "next" => "Next",
        "previous" => "Prev",
        "stop" => "Stop",
        "mute" => "Mute",
        "volumeUp" => "Vol +",
        "volumeDown" => "Vol −",
        _ => "Play / Pause",
    };

    protected override string? Glyph => Settings.Key is "next" or "previous" or "stop" or "mute" or "volumeUp" or "volumeDown" ? Settings.Key : "playPause";
    protected override SKColor DefaultAccent => KeyCanvas.Color("#38bdf8");

    public override Task OnKeyDownAsync()
    {
        WindowsInput.Tap(Settings.Key switch
        {
            "next" => WindowsInput.MediaNext,
            "previous" => WindowsInput.MediaPrevious,
            "stop" => WindowsInput.MediaStop,
            "mute" => WindowsInput.VolumeMute,
            "volumeUp" => WindowsInput.VolumeUp,
            "volumeDown" => WindowsInput.VolumeDown,
            _ => WindowsInput.MediaPlayPause,
        });
        return Task.CompletedTask;
    }
}

public sealed class VolumeKnobSettings
{
    /// <summary>Volume key presses per knob tick (each is 2 % on Windows).</summary>
    [Description("How much one click of the knob changes. 1 is 2 %.")]
    public int Step { get; set; } = 1;
}

/// <summary>media.volume (knob): turn for volume, press to mute.</summary>
public sealed class VolumeKnobAction : DeckAction<VolumeKnobSettings>
{
    public override Task OnTurnAsync(int ticks)
    {
        WindowsInput.Tap(ticks > 0 ? WindowsInput.VolumeUp : WindowsInput.VolumeDown, Math.Abs(ticks) * Math.Max(1, Settings.Step));
        return Task.CompletedTask;
    }

    public override Task OnKeyDownAsync()
    {
        WindowsInput.Tap(WindowsInput.VolumeMute);
        return Task.CompletedTask;
    }
}

public sealed class KnobKeysSettings
{
    /// <summary>Chord sent per clockwise tick, e.g. "Ctrl+Right".</summary>
    [DisplayName("Turned right")]
    [Format(SettingFormat.Shortcut)]
    public string? Clockwise { get; set; }

    [DisplayName("Turned left")]
    [Format(SettingFormat.Shortcut)]
    public string? CounterClockwise { get; set; }

    /// <summary>Chord sent on press.</summary>
    [DisplayName("Pressed")]
    [Format(SettingFormat.Shortcut)]
    public string? Press { get; set; }
}

/// <summary>knob.keys (knob): any hotkey per direction and on press (scrubbing, zoom, tabs).</summary>
public sealed class KnobKeysAction : DeckAction<KnobKeysSettings>
{
    public override Task OnTurnAsync(int ticks)
    {
        if ((ticks > 0 ? Settings.Clockwise : Settings.CounterClockwise) is { } chord)
        {
            var keys = WindowsInput.ParseChord(chord);
            for (var i = 0; i < Math.Abs(ticks); i++)
                WindowsInput.SendChord(keys);
        }
        return Task.CompletedTask;
    }

    public override Task OnKeyDownAsync()
    {
        if (Settings.Press is { } chord)
            WindowsInput.SendChord(WindowsInput.ParseChord(chord));
        return Task.CompletedTask;
    }
}

public sealed class AudioMuteSettings : LabelSettings
{
    [Description("What to mute.")]
    [Choices("speakers", "microphone")]
    public string Device { get; set; } = "speakers";

    [DisplayName("Icon while on")]
    [Icon]
    public string? OnIcon { get; set; }

    [DisplayName("Icon while muted")]
    [Icon]
    public string? MutedIcon { get; set; }
}

/// <summary>
/// audio.mute: mutes or unmutes the default speakers or microphone, and shows the real state,
/// also when something else (Teams, the keyboard) changed it.
/// </summary>
[LiveState("on", "On", "#34d399")]
[LiveState("muted", "Muted", "#ef4444", LiveLook.Frame)]
public sealed class AudioMuteAction : DeckAction<AudioMuteSettings>
{
    private bool? _muted;
    private Timer? _watch;

    public override ActionFace Face
    {
        get
        {
            var mic = Device == AudioDevice.Microphone;
            var accent = Settings.Color is { } c ? KeyCanvas.Color(c) : Theme.Error;
            var icon = Settings.MutedIcon is { Length: > 0 } m ? m : mic ? "mic-off" : "volume-x";
            return new ActionFace(Settings.Label ?? Title ?? (mic ? "Mute microphone" : "Mute sound"), accent, (canvas, x, y, size) => canvas.Icon(icon, x, y, size, accent));
        }
    }

    private AudioDevice Device => string.Equals(Settings.Device, "microphone", StringComparison.OrdinalIgnoreCase) ? AudioDevice.Microphone : AudioDevice.Speakers;

    public override Task OnAppearAsync()
    {
        _muted = WindowsAudio.IsMuted(Device);
        // Core Audio has change callbacks, but a cheap poll also follows default-device switches.
        _watch = new Timer(_ =>
        {
            var now = WindowsAudio.IsMuted(Device);
            if (now != _muted)
            {
                _muted = now;
                Redraw();
            }
        }, null, TimeSpan.FromMilliseconds(700), TimeSpan.FromMilliseconds(700));
        return Task.CompletedTask;
    }

    public override Task OnDisappearAsync()
    {
        _watch?.Dispose();
        _watch = null;
        return Task.CompletedTask;
    }

    public override Task OnKeyDownAsync()
    {
        var current = WindowsAudio.IsMuted(Device);
        if (current is { } muted && WindowsAudio.SetMuted(Device, !muted) is { } now)
            _muted = now;
        else
            ShowAlert();
        Redraw();
        return Task.CompletedTask;
    }

    public override void RenderPlaceholder(KeyCanvas canvas) => Render(canvas);

    public override void Render(KeyCanvas canvas)
    {
        var mic = Device == AudioDevice.Microphone;
        var muted = _muted == true;
        var accent = Settings.Color is { } c ? KeyCanvas.Color(c) : muted ? Theme.Error : Theme.Ok;
        if (canvas.Live(muted ? "muted" : "on", out var live, Settings.Color is null ? null : accent))
        {
            accent = live.Color;
        }
        else
        {
            canvas.Surface(accent, emphasis: muted ? 1 : 0);
            if (muted)
                canvas.AccentPill(accent);
        }
        var icon = muted
            ? Settings.MutedIcon is { Length: > 0 } m ? m : mic ? "mic-off" : "volume-x"
            : Settings.OnIcon is { Length: > 0 } o ? o : mic ? "mic" : "volume-2";
        var label = Settings.Label ?? Title ?? (_muted is null ? "No device" : muted ? "Muted" : mic ? "Mic on" : "Sound on");
        canvas.IconAndLabel((x, y, size) => canvas.Icon(icon, x, y, size, accent), label, Theme.Text, maxLines: 1, top: 20);
    }
}
