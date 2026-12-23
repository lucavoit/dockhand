using System.ComponentModel;
using Dockhand.Actions.Desktop;
using Dockhand.Core.Actions;
using Dockhand.Core.Rendering;
using SkiaSharp;

namespace Dockhand.Actions.ShareNot;

public sealed class ScreenshotSettings : LabelSettings
{
    [Description("gif and mp4 record the screen with ShareNot: press to start, press again to stop.")]
    [Choices("screenshot", "gif", "mp4")]
    public string Capture { get; set; } = "screenshot";

    [DisplayName("Area")]
    [Description("snip: pick an area. window: the one in front. screen: the whole screen. last: the same area again (ShareNot). clipboard: all screens. Recordings of a screen ask for the area.")]
    [Choices("snip", "window", "screen", "last", "clipboard")]
    public string Mode { get; set; } = "snip";

    [DisplayName("Take it with")]
    [Description("For screenshots. Recordings always use ShareNot. Without ShareNot on this PC, Windows takes them.")]
    [Choices("windows", "sharenot")]
    public string Tool { get; set; } = "windows";
}

/// <summary>
/// system.screenshot: a screenshot by Windows' own shortcuts or by ShareNot, or a GIF or MP4 recording
/// by ShareNot. A recording key shows the time and stops whatever recording runs.
/// </summary>
public sealed class ScreenshotAction(ShareNotClient client) : LabelledAction<ScreenshotSettings>
{
    private readonly RecordingKeyState _recording = new(client) { Caption = "Stop" };
    private IDisposable? _watch;

    private bool Records => IsRecording(Settings.Capture);

    /// <summary>The clock must not come back from the cache at the next start.</summary>
    public override bool IsAnimated => base.IsAnimated || (Records && _recording.IsLive);

    protected override string DefaultIcon => Settings.Capture switch
    {
        "gif" => "film",
        "mp4" => "video",
        _ => Settings.Mode == "snip" ? "scan" : "camera",
    };

    protected override string DefaultLabel => Settings.Capture switch
    {
        "gif" => "GIF",
        "mp4" => "MP4",
        _ => Settings.Mode switch
        {
            "screen" => "Screenshot",
            "window" => "Window shot",
            "clipboard" => Settings.Tool == "sharenot" ? "All screens" : "Copy screen",
            "last" => "Same area",
            _ => "Snip",
        },
    };

    protected override SKColor DefaultAccent => Records ? RecordingKeyState.Accent : CaptureTools.Green;

    public static bool IsRecording(string capture) => capture is "gif" or "mp4";

    public static string Chord(string mode) => mode switch
    {
        "screen" => "Win+PrintScreen",
        "window" => "Alt+PrintScreen",
        "clipboard" => "PrintScreen",
        _ => "Win+Shift+S",
    };

    /// <summary>ShareNot's name for a capture.</summary>
    public static string Command(string capture, string mode) => (capture, mode) switch
    {
        ("gif", "window") => "ScreenRecorderGIFActiveWindow",
        ("gif", "last") => "StartScreenRecorderGIF",
        ("gif", _) => "ScreenRecorderGIF",
        ("mp4", "window") => "ScreenRecorderActiveWindow",
        ("mp4", "last") => "StartScreenRecorder",
        ("mp4", _) => "ScreenRecorder",
        (_, "window") => "ActiveWindow",
        (_, "screen") => "ActiveMonitor",
        (_, "clipboard") => "PrintScreen",
        (_, "last") => "LastRegion",
        _ => "RectangleRegion",
    };

    public override Task OnAppearAsync()
    {
        if (Records)
            _watch = _recording.Watch(Redraw);
        return base.OnAppearAsync();
    }

    public override Task OnDisappearAsync()
    {
        _watch?.Dispose();
        _watch = null;
        return base.OnDisappearAsync();
    }

    public override Task OnKeyDownAsync()
    {
        Take(client, Settings.Capture, Settings.Mode, Settings.Tool);
        return Task.CompletedTask;
    }

    internal static void Take(ShareNotClient client, string capture, string mode, string tool)
    {
        if (IsRecording(capture))
            client.Record(Command(capture, mode));
        else if (tool == "sharenot" && client.IsInstalled)
            client.Run(Command(capture, mode));
        else
            WindowsInput.SendChord(WindowsInput.ParseChord(Chord(mode)));
    }

    public override void Render(KeyCanvas canvas)
    {
        if (Records && _recording.IsLive)
            _recording.Draw(canvas);
        else
            base.Render(canvas);
    }
}
